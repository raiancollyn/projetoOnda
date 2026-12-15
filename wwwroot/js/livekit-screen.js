import {
    LocalAudioTrack,
    Room,
    RoomEvent,
    Track,
    VideoPreset,
    VideoQuality,
    createLocalAudioTrack,
    createLocalVideoTrack,
    createLocalScreenTracks
} from "./vendor/livekit-client.esm.mjs";
import {
    state,
    resumeAudioContext,
    notifyMediaState,
    notifyError,
    screenErrorMessage,
    stopLocalTrack
} from "./livekit-shared.js";
import { syncMediaElements, unpublishLocalTrack } from "./livekit-peers.js";
import { detectPreferredHardwareCodec } from "./codec-support.js";
function buildScreenCaptureOptions(allowAudio = true) {
    const withAudio = Boolean(allowAudio);
    const supported = navigator.mediaDevices?.getSupportedConstraints?.() || {};
    const audioConstraints = {
        suppressLocalAudioPlayback: false
    };
    if (supported.restrictOwnAudio) {
        // Remove o áudio gerado pela própria guia do Onda da captura de
        // sistema, evitando que a voz dos outros volte como eco.
        audioConstraints.restrictOwnAudio = true;
    }

    return {
        audio: withAudio ? audioConstraints : false,
        resolution: {
            width: state.quality.width,
            height: state.quality.height,
            frameRate: state.quality.frameRate
        },
        contentHint: state.quality.contentMode === "motion" ? "motion" : "detail",
        selfBrowserSurface: "exclude",
        surfaceSwitching: "include",
        systemAudio: withAudio ? "include" : "exclude"
    };
}

function buildScreenSimulcastLayers(quality) {
    // Camadas baixas para miniaturas e espectadores com pouca banda. A camada
    // principal continua sendo screenShareEncoding (preset escolhido).
    const layers = [
        new VideoPreset(640, 360, 300_000, 15, "low")
    ];

    if (quality.height >= 1080) {
        const motion = quality.contentMode === "motion";
        layers.push(new VideoPreset(
            1280,
            720,
            motion ? 2_000_000 : 1_500_000,
            motion ? 30 : 15,
            "medium"
        ));
    }

    return layers;
}

async function resolveScreenPublishCodec() {
    if (state.quality.codec && state.quality.codec !== "auto") {
        return state.quality.codec;
    }

    try {
        return await detectPreferredHardwareCodec();
    } catch {
        return null;
    }
}

function buildScreenPublishOptions(codec = null) {
    const options = {
        source: Track.Source.ScreenShare,
        name: "screen",
        simulcast: true,
        screenShareEncoding: {
            maxBitrate: state.quality.bitrateKbps * 1000,
            maxFramerate: state.quality.frameRate,
            priority: "high"
        },
        screenShareSimulcastLayers: buildScreenSimulcastLayers(state.quality),
        degradationPreference: state.quality.contentMode === "motion"
            ? "maintain-framerate"
            : "maintain-resolution"
    };

    if (codec) {
        options.videoCodec = codec;
    }

    return options;
}

async function publishScreenTracks(videoTrack, audioTrack, audioEnabled = true) {
    const autoSelected = !state.quality.codec || state.quality.codec === "auto";
    let codec = await resolveScreenPublishCodec();
    try {
        try {
            await state.room.localParticipant.publishTrack(videoTrack, buildScreenPublishOptions(codec));
        } catch (error) {
            // Se o codec detectado não puder ser publicado nesta sala, volta ao
            // padrão do LiveKit antes de desistir do compartilhamento.
            if (!autoSelected || !codec) {
                throw error;
            }

            console.warn("Onda: codec detectado falhou; usando o padrão do LiveKit.", error);
            codec = null;
            await state.room.localParticipant.publishTrack(videoTrack, buildScreenPublishOptions(null));
        }
    } catch (error) {
        console.warn("Onda: screen video publish failed", error);
        stopLocalTrack(videoTrack);
        stopLocalTrack(audioTrack);
        notifyError("screen", "Não foi possível publicar a tela no servidor de mídia.");
        return false;
    }

    let audioPublished = false;
    if (audioTrack) {
        if (audioTrack.mediaStreamTrack) {
            audioTrack.mediaStreamTrack.enabled = audioEnabled;
            audioTrack.mediaStreamTrack.contentHint = "music";
        }

        try {
            await state.room.localParticipant.publishTrack(audioTrack, {
                source: Track.Source.ScreenShareAudio,
                name: "screen-audio"
            });
            audioPublished = true;
        } catch (error) {
            console.warn("Onda: screen audio publish failed", error);
            stopLocalTrack(audioTrack);
            audioTrack = null;
        }
    }

    state.local.screenVideoTrack = videoTrack;
    state.local.screenAudioTrack = audioPublished ? audioTrack : null;
    state.local.screenOn = true;
    state.local.screenWithAudio = audioPublished;
    state.local.presentationTrack = videoTrack;
    state.local.presentationKind = "screen";

    videoTrack.mediaStreamTrack.addEventListener("ended", handleScreenEnded, { once: true });
    if (audioPublished && audioTrack?.mediaStreamTrack) {
        audioTrack.mediaStreamTrack.addEventListener(
            "ended",
            handleScreenAudioEnded,
            { once: true }
        );
    }

    return true;
}

export async function toggleScreenShare(allowAudio = true) {
    if (!state.initialized || !state.room || state.screenBusy) {
        return;
    }

    resumeAudioContext();

    if (state.local.screenOn) {
        await stopScreenSession(true);
        return;
    }

    if (!window.isSecureContext ||
        !navigator.mediaDevices ||
        typeof navigator.mediaDevices.getDisplayMedia !== "function") {
        notifyError(
            "screen",
            "Seu navegador não permite compartilhar a tela nesta página. Tente Chrome, Edge ou Firefox."
        );
        return;
    }

    state.screenBusy = true;

    try {
        let tracks;
        try {
            tracks = await createLocalScreenTracks(buildScreenCaptureOptions(allowAudio));
        } catch (error) {
            if (error?.name !== "NotAllowedError" && error?.name !== "AbortError") {
                notifyError("screen", screenErrorMessage(error));
            }
            return;
        }

        if (!state.initialized || !state.room) {
            tracks.forEach((track) => stopLocalTrack(track));
            return;
        }

        const videoTrack = tracks.find((track) => track.kind === "video") || null;
        const audioTrack = tracks.find((track) => track.kind === "audio") || null;

        if (!videoTrack) {
            tracks.forEach((track) => stopLocalTrack(track));
            notifyError("screen", "Nenhuma tela foi compartilhada.");
            return;
        }

        videoTrack.mediaStreamTrack.contentHint =
            state.quality.contentMode === "motion" ? "motion" : "detail";

        await stopScreenSession(false);

        const published = await publishScreenTracks(videoTrack, audioTrack);
        if (!published) {
            notifyMediaState();
            syncMediaElements();
            return;
        }

        notifyMediaState();
        syncMediaElements();
    } finally {
        state.screenBusy = false;
    }
}

export async function switchScreenSource(allowAudio = true) {
    if (!state.initialized || !state.room || state.screenBusy || !state.local.screenOn) {
        return false;
    }

    state.screenBusy = true;
    try {
        let tracks;
        try {
            tracks = await createLocalScreenTracks(buildScreenCaptureOptions(allowAudio));
        } catch (error) {
            if (error?.name !== "NotAllowedError" && error?.name !== "AbortError") {
                notifyError("screen", screenErrorMessage(error));
            }
            return false;
        }

        const videoTrack = tracks.find((track) => track.kind === "video") || null;
        const audioTrack = tracks.find((track) => track.kind === "audio") || null;

        if (!videoTrack) {
            tracks.forEach((track) => stopLocalTrack(track));
            notifyError("screen", "Nenhuma tela foi compartilhada.");
            return false;
        }

        videoTrack.mediaStreamTrack.contentHint =
            state.quality.contentMode === "motion" ? "motion" : "detail";

        const audioWasEnabled = state.local.screenAudioTrack?.mediaStreamTrack?.enabled ?? true;

        // A captura nova já foi obtida; só agora a transmissão antiga é trocada.
        await stopScreenSession(false);
        const published = await publishScreenTracks(videoTrack, audioTrack, audioWasEnabled);
        if (!published) {
            notifyMediaState();
            syncMediaElements();
            return false;
        }

        notifyMediaState();
        syncMediaElements();
        return true;
    } finally {
        state.screenBusy = false;
    }
}

export function setScreenAudioEnabled(enabled) {
    if (!state.initialized || !state.local.screenOn || !state.local.screenAudioTrack?.mediaStreamTrack) {
        return false;
    }

    state.local.screenAudioTrack.mediaStreamTrack.enabled = Boolean(enabled);
    return true;
}

function handleScreenEnded() {
    if (state.initialized && state.local.screenOn) {
        void stopScreenSession(true);
    }
}

function handleScreenAudioEnded() {
    if (!state.initialized || !state.local.screenOn) {
        return;
    }

    const track = state.local.screenAudioTrack;
    state.local.screenAudioTrack = null;
    state.local.screenWithAudio = false;
    void unpublishLocalTrack(track);
    stopLocalTrack(track);
    notifyMediaState();
}

async function stopScreenSession(notifyServer) {
    if (!state.local.screenOn && !state.local.screenVideoTrack && !state.local.screenAudioTrack) {
        return;
    }

    const videoTrack = state.local.screenVideoTrack;
    const audioTrack = state.local.screenAudioTrack;

    if (videoTrack?.mediaStreamTrack) {
        videoTrack.mediaStreamTrack.removeEventListener("ended", handleScreenEnded);
    }
    if (audioTrack?.mediaStreamTrack) {
        audioTrack.mediaStreamTrack.removeEventListener("ended", handleScreenAudioEnded);
    }

    state.local.screenVideoTrack = null;
    state.local.screenAudioTrack = null;
    state.local.screenOn = false;
    state.local.screenWithAudio = false;
    if (state.local.presentationKind === "screen") {
        state.local.presentationTrack = null;
        state.local.presentationKind = null;
    }

    await unpublishLocalTrack(audioTrack);
    await unpublishLocalTrack(videoTrack);
    stopLocalTrack(audioTrack);
    stopLocalTrack(videoTrack);

    if (notifyServer) {
        notifyMediaState();
        syncMediaElements();
    }
}

/* ------------------------------------------------------------------ */
/* Remote tracks and video elements                                   */
/* ------------------------------------------------------------------ */

