import {
    state,
    SPEAKING_THRESHOLD,
    SPEAKING_HANGOVER_MS,
    getAudioContext,
    resumeAudioContexts,
    notify,
    notifyMediaState,
    notifyError,
    microphoneErrorMessage,
    cameraErrorMessage,
    screenErrorMessage,
    stopTrack
} from "./webrtc-shared.js";
import {
    handleScreenAudioEnded,
    handleScreenEnded,
    replaceAllScreenAudioTracks,
    replaceAllVideoTracks,
    stopCameraSession,
    stopScreenSession
} from "./webrtc-media-core.js";
import { applyScreenQualityToPeers } from "./webrtc-quality.js";
import { syncMediaElements } from "./webrtc-peers.js";
export async function toggleScreenShare() {
    if (!state.initialized || state.local.screenBusy) {
        return;
    }

    resumeAudioContexts();

    if (state.local.screenOn) {
        stopScreenSession(true);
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

    state.local.screenBusy = true;
    try {
        let displayStream;
        const captureConstraints = {
            frameRate: {
                ideal: state.screenQuality.frameRate,
                max: state.screenQuality.frameRate
            },
            width: { ideal: state.screenQuality.width },
            height: { ideal: state.screenQuality.height }
        };

        try {
            displayStream = await navigator.mediaDevices.getDisplayMedia({
                video: captureConstraints,
                audio: true
            });
        } catch (error) {
            // Closing the browser picker is not an application error.
            if (error?.name !== "NotAllowedError" && error?.name !== "AbortError") {
                notifyError("screen", screenErrorMessage(error));
            }
            return;
        }

        if (!state.initialized) {
            displayStream.getTracks().forEach(stopTrack);
            return;
        }

        const videoTrack = displayStream.getVideoTracks()[0];
        if (!videoTrack) {
            displayStream.getTracks().forEach(stopTrack);
            notifyError("screen", "Nenhuma tela foi compartilhada.");
            return;
        }

        videoTrack.contentHint = state.screenQuality.contentMode === "motion" ? "motion" : "detail";
        const audioTrack = displayStream.getAudioTracks()[0] || null;

        // The camera is replaced only after the screen was acquired.
        if (state.local.cameraOn) {
            stopCameraSession(false);
        }

        state.local.screenStream = displayStream;
        state.local.screenVideoTrack = videoTrack;
        state.local.screenAudioTrack = audioTrack;
        state.local.screenOn = true;
        state.local.screenWithAudio = Boolean(audioTrack);
        state.local.presentationStream = new MediaStream([videoTrack]);
        state.local.presentationKind = "screen";

        videoTrack.addEventListener("ended", handleScreenEnded, { once: true });
        if (audioTrack) {
            audioTrack.addEventListener("ended", handleScreenAudioEnded, { once: true });
            audioTrack.contentHint = "music";
        }

        replaceAllVideoTracks(videoTrack);
        replaceAllScreenAudioTracks(audioTrack || state.local.placeholderScreenAudioTrack);
        await applyScreenQualityToPeers();
        notifyMediaState();
        syncMediaElements();
    } finally {
        state.local.screenBusy = false;
    }
}


export async function switchScreenSource() {
    if (!state.initialized || state.local.screenBusy || !state.local.screenOn) {
        return false;
    }

    state.local.screenBusy = true;
    try {
        let displayStream;
        try {
            displayStream = await navigator.mediaDevices.getDisplayMedia({
                video: {
                    frameRate: {
                        ideal: state.screenQuality.frameRate,
                        max: state.screenQuality.frameRate
                    },
                    width: { ideal: state.screenQuality.width },
                    height: { ideal: state.screenQuality.height }
                },
                audio: true
            });
        } catch (error) {
            if (error?.name !== "NotAllowedError" && error?.name !== "AbortError") {
                notifyError("screen", screenErrorMessage(error));
            }
            return false;
        }

        const videoTrack = displayStream.getVideoTracks()[0] || null;
        if (!videoTrack) {
            displayStream.getTracks().forEach(stopTrack);
            notifyError("screen", "Nenhuma tela foi compartilhada.");
            return false;
        }

        const audioTrack = displayStream.getAudioTracks()[0] || null;
        const oldVideoTrack = state.local.screenVideoTrack;
        const oldAudioTrack = state.local.screenAudioTrack;
        const oldStream = state.local.screenStream;
        const audioWasEnabled = oldAudioTrack?.enabled ?? true;

        if (oldVideoTrack) {
            oldVideoTrack.removeEventListener("ended", handleScreenEnded);
        }
        if (oldAudioTrack) {
            oldAudioTrack.removeEventListener("ended", handleScreenAudioEnded);
        }

        videoTrack.contentHint = state.screenQuality.contentMode === "motion" ? "motion" : "detail";
        if (audioTrack) {
            audioTrack.contentHint = "music";
            audioTrack.enabled = audioWasEnabled;
        }

        state.local.screenStream = displayStream;
        state.local.screenVideoTrack = videoTrack;
        state.local.screenAudioTrack = audioTrack;
        state.local.screenWithAudio = Boolean(audioTrack);
        state.local.presentationStream = new MediaStream([videoTrack]);
        state.local.presentationKind = "screen";

        videoTrack.addEventListener("ended", handleScreenEnded, { once: true });
        if (audioTrack) {
            audioTrack.addEventListener("ended", handleScreenAudioEnded, { once: true });
        }

        replaceAllVideoTracks(videoTrack);
        replaceAllScreenAudioTracks(audioTrack || state.local.placeholderScreenAudioTrack);
        await applyScreenQualityToPeers();

        if (oldVideoTrack) {
            stopTrack(oldVideoTrack);
        }
        if (oldAudioTrack) {
            stopTrack(oldAudioTrack);
        }
        if (oldStream) {
            oldStream.getTracks().forEach(stopTrack);
        }

        notifyMediaState();
        syncMediaElements();
        return true;
    } finally {
        state.local.screenBusy = false;
    }
}

export function setScreenAudioEnabled(enabled) {
    if (!state.initialized || !state.local.screenOn || !state.local.screenAudioTrack) {
        return false;
    }

    state.local.screenAudioTrack.enabled = Boolean(enabled);
    return true;
}

