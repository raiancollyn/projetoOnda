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
    applyCameraQualityToPeers,
    applyScreenQualityToPeers
} from "./webrtc-quality.js";
import { syncMediaElements } from "./webrtc-peers.js";
export function createPlaceholderMedia() {
    try {
        state.local.placeholderMicTrack = createSilentAudioTrack("mic_placeholder");
        state.local.placeholderScreenAudioTrack = createSilentAudioTrack("screen_placeholder");
        state.local.micTransmitTrack = state.local.placeholderMicTrack;
    } catch (error) {
        console.warn("Onda: silent microphone tracks unavailable", error);
    }

    try {
        state.local.placeholderVideoTrack = createPlaceholderVideoTrack();
    } catch (error) {
        console.warn("Onda: placeholder video track unavailable", error);
    }
}

function createSilentAudioTrack(name) {
    const context = getAudioContext();
    const destination = context.createMediaStreamDestination();
    const gain = context.createGain();
    const oscillator = context.createOscillator();

    gain.gain.value = 0;
    oscillator.frequency.value = 220;
    oscillator.type = "sine";
    oscillator.connect(gain);
    gain.connect(destination);
    oscillator.start();

    const track = destination.stream.getAudioTracks()[0];
    if (track) {
        track.contentHint = "speech";
    }

    state.local.silentNodes.push(oscillator);

    return track || null;
}

function createPlaceholderVideoTrack() {
    const canvas = document.createElement("canvas");
    canvas.width = 16;
    canvas.height = 16;
    const context = canvas.getContext("2d");
    if (context) {
        context.fillStyle = "#07110e";
        context.fillRect(0, 0, canvas.width, canvas.height);
    }

    if (typeof canvas.captureStream !== "function") {
        return null;
    }

    const stream = canvas.captureStream(1);
    const track = stream.getVideoTracks()[0] || null;
    if (track) {
        track.contentHint = "motion";
    }

    state.local.placeholderCanvas = canvas;
    return track;
}


export async function acquireMicrophone(enable) {
    if (!state.initialized) {
        return false;
    }

    if (state.local.micTrack && state.local.micTrack.readyState === "live") {
        setMicrophoneEnabled(enable, true);
        return true;
    }

    if (state.micAcquirePromise) {
        return state.micAcquirePromise;
    }

    if (!window.isSecureContext) {
        notifyMediaState();
        return false;
    }

    if (!navigator.mediaDevices || typeof navigator.mediaDevices.getUserMedia !== "function") {
        notifyError(
            "microphone",
            "Seu navegador não disponibiliza acesso ao microfone nesta página."
        );
        notifyMediaState();
        return false;
    }

    state.micAcquirePromise = (async () => {
        try {
            const stream = await navigator.mediaDevices.getUserMedia({
                audio: {
                    echoCancellation: true,
                    noiseSuppression: true,
                    autoGainControl: true
                },
                video: false
            });

            if (!state.initialized) {
                stream.getTracks().forEach(stopTrack);
                return false;
            }

            stopTrack(state.local.micTrack);
            state.local.micStream = stream;
            state.local.micTrack = stream.getAudioTracks()[0] || null;
            state.local.micTransmitTrack = state.local.micTrack || state.local.placeholderMicTrack;
            state.local.hasMic = Boolean(state.local.micTrack);

            if (!state.local.micTrack) {
                throw new Error("Nenhuma faixa de áudio foi encontrada.");
            }

            state.local.micTrack.addEventListener("ended", handleMicrophoneEnded, { once: true });

            for (const peer of state.peers.values()) {
                replaceSenderTrack(peer.micSender, state.local.micTransmitTrack);
            }

            setMicrophoneEnabled(enable !== false, false);
            startSpeakingMonitor();
            notifyMediaState();
            return true;
        } catch (error) {
            state.local.hasMic = false;
            state.local.micOn = false;
            stopSpeakingMonitor(true);
            notifyMediaState();
            notifyError("microphone", microphoneErrorMessage(error));
            return false;
        } finally {
            state.micAcquirePromise = null;
        }
    })();

    return state.micAcquirePromise;
}

function setMicrophoneEnabled(enabled, notify) {
    const canEnable = enabled && state.local.micTrack && state.local.micTrack.readyState === "live";
    state.local.micOn = Boolean(canEnable);

    if (state.local.micTrack) {
        state.local.micTrack.enabled = state.local.micOn;
    }

    if (state.local.micOn) {
        startSpeakingMonitor();
    } else {
        stopSpeakingMonitor(true);
    }

    if (notify) {
        notifyMediaState();
    }
}

function handleMicrophoneEnded() {
    if (!state.initialized) {
        return;
    }

    state.local.hasMic = false;
    setMicrophoneEnabled(false, false);
    for (const peer of state.peers.values()) {
        replaceSenderTrack(peer.micSender, state.local.placeholderMicTrack);
    }

    notifyMediaState();
    notifyError("microphone", "O microfone foi desconectado. Conecte-o novamente para falar.");
}

export async function toggleMicrophone() {
    if (!state.initialized) {
        return;
    }

    resumeAudioContexts();

    if (state.local.micOn) {
        setMicrophoneEnabled(false, true);
        return;
    }

    if (state.micAcquirePromise) {
        await state.micAcquirePromise;
        return;
    }

    if (state.local.micTrack && state.local.micTrack.readyState === "live") {
        setMicrophoneEnabled(true, true);
        return;
    }

    await acquireMicrophone(true);
}

function startSpeakingMonitor() {
    stopSpeakingMonitor(false);

    if (!state.local.micOn || !state.local.micStream || !state.local.micTrack) {
        return;
    }

    try {
        const context = getAudioContext();
        resumeAudioContexts();
        const source = context.createMediaStreamSource(state.local.micStream);
        const analyser = context.createAnalyser();
        analyser.fftSize = 512;
        analyser.smoothingTimeConstant = 0.35;
        source.connect(analyser);

        state.local.microphoneContextSource = source;
        state.local.microphoneAnalyser = analyser;
        state.local.speakingFrameData = new Uint8Array(analyser.fftSize);
        state.local.lastVoiceAt = 0;

        state.local.speakingTimer = window.setInterval(() => {
            if (!state.local.micOn || !state.local.microphoneAnalyser) {
                return;
            }

            const data = state.local.speakingFrameData;
            state.local.microphoneAnalyser.getByteTimeDomainData(data);

            let sum = 0;
            for (let i = 0; i < data.length; i += 1) {
                const value = (data[i] - 128) / 128;
                sum += value * value;
            }

            const rms = Math.sqrt(sum / data.length);
            const now = performance.now();
            if (rms > SPEAKING_THRESHOLD) {
                state.local.lastVoiceAt = now;
            }

            const isSpeaking = now - state.local.lastVoiceAt < SPEAKING_HANGOVER_MS;
            setLocalSpeaking(isSpeaking);
        }, 110);
    } catch (error) {
        console.warn("Onda: speaking detection unavailable", error);
    }
}

export function stopSpeakingMonitor(notifyServer) {
    if (state.local.speakingTimer) {
        window.clearInterval(state.local.speakingTimer);
        state.local.speakingTimer = null;
    }

    if (state.local.microphoneContextSource) {
        try {
            state.local.microphoneContextSource.disconnect();
        } catch {
            // Already disconnected.
        }
        state.local.microphoneContextSource = null;
    }

    state.local.microphoneAnalyser = null;
    state.local.speakingFrameData = null;

    if (state.local.speaking) {
        state.local.speaking = false;
        if (notifyServer) {
            notify("OnSpeakingChanged", false);
        }
    }
}

function setLocalSpeaking(value) {
    if (state.local.speaking === value) {
        return;
    }

    state.local.speaking = value;
    notify("OnSpeakingChanged", value);
}

/* ------------------------------------------------------------------ */
/* Camera and screen                                                  */
/* ------------------------------------------------------------------ */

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

function handleCameraEnded() {
    if (state.initialized && state.local.cameraOn) {
        stopCameraSession(true);
    }
}

function stopCameraSession(notifyServer) {
    if (!state.local.cameraOn && !state.local.cameraStream) {
        return;
    }

    if (state.local.cameraTrack) {
        state.local.cameraTrack.removeEventListener("ended", handleCameraEnded);
        stopTrack(state.local.cameraTrack);
    }

    state.local.cameraStream = null;
    state.local.cameraTrack = null;
    state.local.cameraOn = false;

    if (state.local.presentationKind === "camera") {
        state.local.presentationStream = null;
        state.local.presentationKind = null;
    }

    replaceAllVideoTracks(state.local.placeholderVideoTrack);

    if (notifyServer) {
        notifyMediaState();
        syncMediaElements();
    }
}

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

function handleScreenEnded() {
    if (state.initialized && state.local.screenOn) {
        stopScreenSession(true);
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

function handleScreenAudioEnded() {
    if (!state.initialized || !state.local.screenOn) {
        return;
    }

    state.local.screenAudioTrack = null;
    state.local.screenWithAudio = false;
    replaceAllScreenAudioTracks(state.local.placeholderScreenAudioTrack);
    notifyMediaState();
}

function stopScreenSession(notifyServer) {
    if (!state.local.screenOn && !state.local.screenStream) {
        return;
    }

    if (state.local.screenVideoTrack) {
        state.local.screenVideoTrack.removeEventListener("ended", handleScreenEnded);
        stopTrack(state.local.screenVideoTrack);
    }

    if (state.local.screenAudioTrack) {
        state.local.screenAudioTrack.removeEventListener("ended", handleScreenAudioEnded);
        stopTrack(state.local.screenAudioTrack);
    }

    if (state.local.screenStream) {
        state.local.screenStream.getTracks().forEach(stopTrack);
    }

    state.local.screenStream = null;
    state.local.screenVideoTrack = null;
    state.local.screenAudioTrack = null;
    state.local.screenOn = false;
    state.local.screenWithAudio = false;

    if (state.local.presentationKind === "screen") {
        state.local.presentationStream = null;
        state.local.presentationKind = null;
    }

    replaceAllVideoTracks(state.local.placeholderVideoTrack);
    replaceAllScreenAudioTracks(state.local.placeholderScreenAudioTrack);

    if (notifyServer) {
        notifyMediaState();
        syncMediaElements();
    }
}

function replaceAllVideoTracks(track) {
    for (const peer of state.peers.values()) {
        replaceSenderTrack(peer.videoSender, track);
    }
}

function replaceAllScreenAudioTracks(track) {
    for (const peer of state.peers.values()) {
        replaceSenderTrack(peer.screenAudioSender, track);
    }
}

async function replaceSenderTrack(sender, track) {
    if (!sender) {
        return;
    }

    try {
        await sender.replaceTrack(track || null);
    } catch (error) {
        console.warn("Onda: could not replace outgoing track", error);
    }
}

/* ------------------------------------------------------------------ */
/* Screen-share quality                                               */
/* ------------------------------------------------------------------ */

