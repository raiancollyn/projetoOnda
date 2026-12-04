import {
    LocalAudioTrack,
    Room,
    RoomEvent,
    Track,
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
    cameraErrorMessage,
    stopLocalTrack
} from "./livekit-shared.js";
import { syncMediaElements, unpublishLocalTrack } from "./livekit-peers.js";
export async function toggleCamera() {
    if (!state.initialized || !state.room || state.cameraBusy) {
        return;
    }

    resumeAudioContext();

    if (state.local.cameraOn) {
        await stopCameraSession(true);
        return;
    }

    await startCameraWithOptions({ facingMode: "user" });
}

async function startCameraWithOptions(videoOptions = {}) {
    if (!state.initialized || !state.room || state.cameraBusy) {
        return false;
    }

    state.cameraBusy = true;
    try {
        let track;
        try {
            track = await createLocalVideoTrack({
                resolution: {
                    width: state.cameraQuality.width,
                    height: state.cameraQuality.height,
                    frameRate: state.cameraQuality.frameRate
                },
                ...videoOptions
            });
        } catch (error) {
            notifyError("camera", cameraErrorMessage(error));
            return false;
        }

        if (!state.initialized || !state.room) {
            track.stop();
            return false;
        }

        await stopCameraSession(false);
        track.mediaStreamTrack.contentHint = "motion";
        track.mediaStreamTrack.addEventListener("ended", handleCameraEnded, { once: true });

        try {
            await state.room.localParticipant.publishTrack(track, {
                source: Track.Source.Camera,
                name: "camera",
                simulcast: true,
                videoEncoding: {
                    maxBitrate: state.cameraQuality.bitrateKbps * 1000,
                    maxFramerate: state.cameraQuality.frameRate
                },
                degradationPreference: "balanced"
            });
        } catch (error) {
            track.stop();
            notifyError("camera", "Não foi possível publicar a câmera no servidor de mídia.");
            notifyMediaState();
            return false;
        }

        state.local.cameraTrack = track;
        state.local.cameraOn = true;
        state.local.presentationTrack = track;
        state.local.presentationKind = "camera";
        notifyMediaState();
        syncMediaElements();
        return true;
    } finally {
        state.cameraBusy = false;
    }
}

export async function switchCamera(deviceId) {
    if (!state.initialized || !state.room || state.cameraBusy || !state.local.cameraOn || !deviceId) {
        return false;
    }

    await stopCameraSession(true);
    return startCameraWithOptions({ deviceId });
}

export async function getCameraOptions() {
    let devices = [];
    try {
        devices = await navigator.mediaDevices?.enumerateDevices?.() || [];
    } catch {
        devices = [];
    }

    const cameras = devices
        .filter((device) => device.kind === "videoinput")
        .map((device, index) => {
            const label = (device.label || "").trim() || `Câmera ${index + 1}`;
            const lower = label.toLowerCase();
            const facing = /(back|rear|environment|traseira|trás|tras)/.test(lower)
                ? "environment"
                : /(front|user|frontal|frente)/.test(lower)
                    ? "user"
                    : "";
            return { deviceId: device.deviceId, label, facing };
        });

    const mediaTrack = state.local.cameraTrack?.mediaStreamTrack;
    const settings = mediaTrack?.getSettings?.() || {};
    const capabilities = mediaTrack?.getCapabilities?.() || {};

    return {
        devices: cameras,
        activeDeviceId: settings.deviceId || "",
        facingMode: settings.facingMode || "",
        torchSupported: Boolean(capabilities.torch),
        torchOn: Boolean(settings.torch)
    };
}

export async function setCameraTorch(enabled) {
    const mediaTrack = state.local.cameraTrack?.mediaStreamTrack;
    const capabilities = mediaTrack?.getCapabilities?.() || {};
    if (!mediaTrack || !capabilities.torch) {
        return false;
    }

    try {
        await mediaTrack.applyConstraints({ advanced: [{ torch: Boolean(enabled) }] });
        return Boolean(mediaTrack.getSettings?.().torch);
    } catch (error) {
        console.warn("Onda: could not change camera torch", error);
        return false;
    }
}

function handleCameraEnded() {
    if (state.initialized && state.local.cameraOn) {
        void stopCameraSession(true);
    }
}

async function stopCameraSession(notifyServer) {
    if (!state.local.cameraOn && !state.local.cameraTrack) {
        return;
    }

    const track = state.local.cameraTrack;
    if (track?.mediaStreamTrack) {
        track.mediaStreamTrack.removeEventListener("ended", handleCameraEnded);
    }

    state.local.cameraTrack = null;
    state.local.cameraOn = false;
    if (state.local.presentationKind === "camera") {
        state.local.presentationTrack = null;
        state.local.presentationKind = null;
    }

    await unpublishLocalTrack(track);
    stopLocalTrack(track);

    if (notifyServer) {
        notifyMediaState();
        syncMediaElements();
    }
}

/* ------------------------------------------------------------------ */
/* Screen share                                                       */
/* ------------------------------------------------------------------ */

