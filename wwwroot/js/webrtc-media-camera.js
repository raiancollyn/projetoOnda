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
    handleCameraEnded,
    replaceAllVideoTracks,
    stopCameraSession,
    stopScreenSession
} from "./webrtc-media-core.js";
import { applyCameraQualityToPeers } from "./webrtc-quality.js";
import { syncMediaElements } from "./webrtc-peers.js";
export async function toggleCamera() {
    if (!state.initialized || state.local.cameraBusy) {
        return;
    }

    resumeAudioContexts();

    if (state.local.cameraOn) {
        stopCameraSession(true);
        return;
    }

    await startCameraWithConstraints();
}

async function startCameraWithConstraints(videoConstraints = {}) {
    if (!state.initialized || state.local.cameraBusy) {
        return false;
    }

    if (!window.isSecureContext || !navigator.mediaDevices?.getUserMedia) {
        notifyError("camera", "Seu navegador não disponibiliza acesso à câmera nesta página.");
        return false;
    }

    state.local.cameraBusy = true;
    try {
        const constraints = {
            width: { ideal: state.cameraQuality.width },
            height: { ideal: state.cameraQuality.height },
            frameRate: {
                ideal: state.cameraQuality.frameRate,
                max: state.cameraQuality.frameRate
            },
            ...videoConstraints
        };
        if (!constraints.deviceId && !constraints.facingMode) {
            constraints.facingMode = "user";
        }

        let stream;
        try {
            stream = await navigator.mediaDevices.getUserMedia({
                video: constraints,
                audio: false
            });
        } catch (error) {
            notifyError("camera", cameraErrorMessage(error));
            return false;
        }

        if (!state.initialized) {
            stream.getTracks().forEach(stopTrack);
            return false;
        }

        const track = stream.getVideoTracks()[0];
        if (!track) {
            stream.getTracks().forEach(stopTrack);
            notifyError("camera", "Nenhuma câmera foi encontrada.");
            return false;
        }

        // Switching to the camera stops an ongoing screen share only after
        // the camera was acquired successfully.
        if (state.local.screenOn) {
            stopScreenSession(false);
        }

        stopCameraSession(false);
        state.local.cameraStream = stream;
        state.local.cameraTrack = track;
        state.local.cameraOn = true;
        state.local.presentationStream = new MediaStream([track]);
        state.local.presentationKind = "camera";
        track.addEventListener("ended", handleCameraEnded, { once: true });

        replaceAllVideoTracks(track);
        await applyCameraQualityToPeers();
        notifyMediaState();
        syncMediaElements();
        return true;
    } finally {
        state.local.cameraBusy = false;
    }
}

export async function switchCamera(deviceId) {
    if (!state.initialized || state.local.cameraBusy || !state.local.cameraOn || !deviceId) {
        return false;
    }

    stopCameraSession(true);
    return startCameraWithConstraints({ deviceId: { exact: deviceId } });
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

    const track = state.local.cameraTrack;
    const settings = track?.getSettings?.() || {};
    const capabilities = track?.getCapabilities?.() || {};

    return {
        devices: cameras,
        activeDeviceId: settings.deviceId || "",
        facingMode: settings.facingMode || "",
        torchSupported: Boolean(capabilities.torch),
        torchOn: Boolean(settings.torch)
    };
}

export async function setCameraTorch(enabled) {
    const track = state.local.cameraTrack;
    const capabilities = track?.getCapabilities?.() || {};
    if (!track || !capabilities.torch) {
        return false;
    }

    try {
        await track.applyConstraints({ advanced: [{ torch: Boolean(enabled) }] });
        return Boolean(track.getSettings?.().torch);
    } catch (error) {
        console.warn("Onda: could not change camera torch", error);
        return false;
    }
}

