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
import { replaceSenderTrack } from "./webrtc-media-core.js";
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

