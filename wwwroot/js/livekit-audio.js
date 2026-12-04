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
    DEFAULT_SCREEN_QUALITY,
    DEFAULT_CAMERA_QUALITY,
    SPEAKING_THRESHOLD,
    SPEAKING_HANGOVER_MS,
    resumeAudioContext,
    persistAudioPreferences,
    notify,
    notifyMediaState,
    notifyError,
    microphoneErrorMessage,
    cameraErrorMessage,
    screenErrorMessage,
    stopLocalTrack
} from "./livekit-shared.js";
import { syncMediaElements, unpublishLocalTrack } from "./livekit-peers.js";
const RNNOISE_INDEX_URL = new URL("./vendor/rnnoise/index.js", import.meta.url).href;
const RNNOISE_WORKLET_URL = new URL("./vendor/rnnoise/workletProcessor.js", import.meta.url).href;
const RNNOISE_WASM_URL = new URL("./vendor/rnnoise/rnnoise.wasm", import.meta.url).href;
const RNNOISE_SIMD_WASM_URL = new URL("./vendor/rnnoise/rnnoise_simd.wasm", import.meta.url).href;
let rnnoiseBinaryPromise = null;

async function loadRnnoiseModule() {
    state.rnnoiseModulePromise ??= import(RNNOISE_INDEX_URL);
    return state.rnnoiseModulePromise;
}

async function loadRnnoiseBinary() {
    rnnoiseBinaryPromise ??= (async () => {
        const { loadRnnoise } = await loadRnnoiseModule();
        return loadRnnoise({
            url: RNNOISE_WASM_URL,
            simdUrl: RNNOISE_SIMD_WASM_URL
        });
    })();
    return rnnoiseBinaryPromise;
}

async function connectRnnoise(input) {
    if (!input || input.rnnoiseNode) {
        return true;
    }

    if (!input.context.audioWorklet || typeof AudioWorkletNode === "undefined") {
        throw new Error("AudioWorklet indisponível para o RNNoise.");
    }
    if (Math.round(input.context.sampleRate) !== 48000) {
        throw new Error("O RNNoise requer uma taxa de amostragem de 48 kHz.");
    }

    const { RnnoiseWorkletNode } = await loadRnnoiseModule();
    const wasmBinary = await loadRnnoiseBinary();
    if (!state.rnnoiseWorkletReady.has(input.context)) {
        await input.context.audioWorklet.addModule(RNNOISE_WORKLET_URL);
        state.rnnoiseWorkletReady.add(input.context);
    }

    const node = new RnnoiseWorkletNode(input.context, {
        maxChannels: 1,
        wasmBinary
    });
    node.channelCount = 1;
    node.channelCountMode = "explicit";
    node.channelInterpretation = "speakers";
    try {
        input.gain.disconnect();
        input.gain.connect(node);
        node.connect(input.destination);
        input.rnnoiseNode = node;
    } catch (error) {
        try {
            node.disconnect();
            node.destroy?.();
        } catch {
            // Ignore cleanup failures.
        }
        try {
            input.gain.connect(input.destination);
        } catch {
            // The graph may already be closed.
        }
        throw error;
    }
    return true;
}

function disconnectRnnoise(input) {
    if (!input?.rnnoiseNode) {
        return;
    }

    try {
        input.gain.disconnect();
    } catch {
        // Already disconnected.
    }
    try {
        input.rnnoiseNode.disconnect();
        input.rnnoiseNode.destroy?.();
    } catch {
        // Already destroyed.
    }
    input.rnnoiseNode = null;
    input.gain.connect(input.destination);
}

export async function setRnnoiseEnabled(enabled) {
    state.rnnoiseEnabled = Boolean(enabled);
    persistAudioPreferences();

    if (!state.initialized || !state.local.micInput) {
        return true;
    }

    if (!state.rnnoiseEnabled) {
        disconnectRnnoise(state.local.micInput);
        return true;
    }

    try {
        await connectRnnoise(state.local.micInput);
        return true;
    } catch (error) {
        console.warn("Onda: RNNoise could not be enabled", error);
        state.rnnoiseEnabled = false;
        persistAudioPreferences();
        disconnectRnnoise(state.local.micInput);
        return false;
    }
}

export function disposeMicInput(input = state.local.micInput) {
    if (!input) {
        return;
    }

    try {
        input.rnnoiseNode?.destroy?.();
    } catch {
        // Already destroyed.
    }
    try {
        input.rawTrack?.mediaStreamTrack?.removeEventListener("ended", handleMicrophoneEnded);
        input.rawTrack?.stop();
    } catch {
        // The track may already be stopped.
    }
    try {
        input.context?.close();
    } catch {
        // The context may already be closed.
    }
    if (state.local.micInput === input) {
        state.local.micInput = null;
    }
}

async function createGainProcessedMicrophoneTrack(rawTrack) {
    const AudioContextCtor = window.AudioContext || window.webkitAudioContext;
    if (!AudioContextCtor) {
        return rawTrack;
    }

    let context = null;
    try {
        try {
            context = new AudioContextCtor({ latencyHint: "interactive", sampleRate: 48000 });
        } catch {
            context = new AudioContextCtor({ latencyHint: "interactive" });
        }
        await context.resume();
        if (context.state !== "running") {
            await context.close();
            return rawTrack;
        }

        const source = context.createMediaStreamSource(new MediaStream([rawTrack.mediaStreamTrack]));
        const gain = context.createGain();
        gain.gain.value = state.inputVolume;
        gain.channelCount = 1;
        gain.channelCountMode = "explicit";
        gain.channelInterpretation = "speakers";
        const destination = context.createMediaStreamDestination();
        destination.channelCount = 1;
        destination.channelCountMode = "explicit";
        destination.channelInterpretation = "speakers";
        source.connect(gain);
        gain.connect(destination);

        const processedMediaTrack = destination.stream.getAudioTracks()[0];
        // A track created by MediaStreamAudioDestinationNode rejects most
        // constraints. Keep constraint negotiation a no-op for this synthetic
        // track so audio processors can use it.
        try {
            Object.defineProperty(processedMediaTrack, "applyConstraints", {
                value: async () => {},
                configurable: true
            });
        } catch {
            // Older browsers may not allow overriding the method.
        }

        const processedTrack = new LocalAudioTrack(
            processedMediaTrack,
            undefined,
            false,
            context
        );
        const input = { rawTrack, context, source, gain, destination, processedTrack, rnnoiseNode: null };
        state.local.micInput = input;
        state.local.micDeviceId = rawTrack.mediaStreamTrack.getSettings?.().deviceId || state.inputDeviceId;
        rawTrack.mediaStreamTrack.addEventListener("ended", handleMicrophoneEnded, { once: true });
        if (state.rnnoiseEnabled) {
            try {
                await connectRnnoise(input);
            } catch (error) {
                console.warn("Onda: RNNoise could not be attached", error);
                state.rnnoiseEnabled = false;
                persistAudioPreferences();
            }
        }
        return processedTrack;
    } catch (error) {
        console.warn("Onda: microphone gain processing unavailable", error);
        if (context) {
            try {
                await context.close();
            } catch {
                // Ignore.
            }
        }
        return rawTrack;
    }
}

async function createMicrophoneTrackWithFallback() {
    const baseOptions = {
        echoCancellation: state.echoCancellation,
        noiseSuppression: state.noiseSuppression,
        autoGainControl: state.processingIntensity !== "aggressive"
    };

    try {
        return await createLocalAudioTrack({
            ...baseOptions,
            ...(state.inputDeviceId ? { deviceId: { exact: state.inputDeviceId } } : {})
        });
    } catch (error) {
        if (!state.inputDeviceId) {
            throw error;
        }

        // The saved device may have been disconnected. Fall back to the
        // system default and remember that choice.
        state.inputDeviceId = "";
        persistAudioPreferences();
        return createLocalAudioTrack(baseOptions);
    }
}

export async function acquireMicrophone(enable) {    if (!state.initialized || !state.room) {
        return false;
    }

    if (state.local.micTrack?.mediaStreamTrack?.readyState === "live") {
        await setMicrophoneEnabled(enable, true);
        return true;
    }

    if (state.micAcquirePromise) {
        return state.micAcquirePromise;
    }

    if (!window.isSecureContext) {
        notifyMediaState();
        return false;
    }

    state.micAcquirePromise = (async () => {
        try {
            const rawTrack = await createMicrophoneTrackWithFallback();
            const track = await createGainProcessedMicrophoneTrack(rawTrack);

            if (!state.initialized || !state.room) {
                track.stop();
                disposeMicInput();
                return false;
            }

            state.local.micTrack = track;
            state.local.hasMic = true;
            applyInputVolumeToTrack(track);
            track.mediaStreamTrack.addEventListener("ended", handleMicrophoneEnded, { once: true });

            await state.room.localParticipant.publishTrack(track, {
                source: Track.Source.Microphone,
                name: "microphone",
                dtx: true,
                red: true
            });

            await setMicrophoneEnabled(enable !== false, false);
            notifyMediaState();
            return true;
        } catch (error) {
            disposeMicInput();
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

async function setMicrophoneEnabled(enabled, notify) {
    const canEnable = enabled && state.local.micTrack?.mediaStreamTrack?.readyState === "live";
    state.local.micOn = Boolean(canEnable);

    if (state.local.micTrack) {
        try {
            if (state.local.micOn) {
                await state.local.micTrack.unmute();
            } else {
                await state.local.micTrack.mute();
            }
        } catch {
            // The track may have ended.
        }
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

export async function toggleMicrophone() {
    if (!state.initialized) {
        return;
    }

    resumeAudioContext();

    if (state.local.micOn) {
        await setMicrophoneEnabled(false, true);
        return;
    }

    if (state.micAcquirePromise) {
        await state.micAcquirePromise;
        return;
    }

    if (state.local.micTrack?.mediaStreamTrack?.readyState === "live") {
        await setMicrophoneEnabled(true, true);
        return;
    }

    await acquireMicrophone(true);
}

function clampVolume(value) {
    const number = Number(value);
    return Number.isFinite(number) ? Math.min(1, Math.max(0, number)) : 1;
}

function applyInputVolumeToTrack(track = state.local.micTrack) {
    if (state.local.micInput?.gain) {
        const context = state.local.micInput.context;
        const now = context?.currentTime ?? 0;
        state.local.micInput.gain.gain.setTargetAtTime(state.inputVolume, now, 0.02);
        return;
    }

    const mediaTrack = track?.mediaStreamTrack;
    if (!mediaTrack || typeof mediaTrack.applyConstraints !== "function") {
        return;
    }

    mediaTrack.applyConstraints({ volume: state.inputVolume }).catch(() => {
        // Some browsers do not expose input gain as a track constraint.
    });
}

export function setAudioInputVolume(value) {
    state.inputVolume = clampVolume(value);
    applyInputVolumeToTrack();
    persistAudioPreferences();
    return state.inputVolume;
}

export async function switchAudioInput(deviceId, force = false) {
    if (!state.initialized || !state.room || !deviceId) {
        return false;
    }

    if (!force && deviceId === state.inputDeviceId && state.local.micTrack?.mediaStreamTrack?.readyState === "live") {
        return true;
    }

    const wasOn = state.local.micOn;
    const oldTrack = state.local.micTrack;
    const oldInput = state.local.micInput;
    state.inputDeviceId = deviceId;

    try {
        const rawTrack = await createLocalAudioTrack({
            echoCancellation: state.echoCancellation,
            noiseSuppression: state.noiseSuppression,
            autoGainControl: state.processingIntensity !== "aggressive",
            deviceId: { exact: deviceId }
        });
        const nextTrack = await createGainProcessedMicrophoneTrack(rawTrack);

        if (!state.initialized || !state.room) {
            stopLocalTrack(nextTrack);
            if (state.local.micInput && state.local.micInput !== oldInput) {
                disposeMicInput();
            }
            state.local.micInput = oldInput;
            return false;
        }

        nextTrack.mediaStreamTrack.addEventListener("ended", handleMicrophoneEnded, { once: true });
        state.local.micTrack = nextTrack;
        state.local.hasMic = true;
        applyInputVolumeToTrack(nextTrack);
        await state.room.localParticipant.publishTrack(nextTrack, {
            source: Track.Source.Microphone,
            name: "microphone",
            dtx: true,
            red: true
        });

        await setMicrophoneEnabled(wasOn, false);

        if (oldTrack) {
            oldTrack.mediaStreamTrack.removeEventListener("ended", handleMicrophoneEnded);
            await unpublishLocalTrack(oldTrack);
            stopLocalTrack(oldTrack);
        }
        disposeMicInput(oldInput);

        persistAudioPreferences();
        notifyMediaState();
        return true;
    } catch (error) {
        if (state.local.micInput && state.local.micInput !== oldInput) {
            disposeMicInput();
        }
        if (state.local.micTrack && state.local.micTrack !== oldTrack) {
            stopLocalTrack(state.local.micTrack);
        }
        state.local.micTrack = oldTrack;
        state.local.hasMic = Boolean(oldTrack);
        state.local.micInput = oldInput;
        state.inputDeviceId = "";
        persistAudioPreferences();
        notifyError("microphone", "Não foi possível trocar o microfone.");
        return false;
    }
}

export async function setAudioProcessing(noise, echo, intensity) {
    state.noiseSuppression = Boolean(noise);
    state.echoCancellation = Boolean(echo);
    state.processingIntensity = ["soft", "standard", "aggressive"].includes(intensity)
        ? intensity
        : "standard";
    persistAudioPreferences();

    const track = state.local.micTrack?.mediaStreamTrack;
    if (track && typeof track.applyConstraints === "function") {
        try {
            await track.applyConstraints({
                noiseSuppression: state.noiseSuppression,
                echoCancellation: state.echoCancellation,
                autoGainControl: state.processingIntensity !== "aggressive"
            });
        } catch (error) {
            console.warn("Onda: could not apply audio processing live", error);
        }
    }

    // Some browsers keep the old DSP settings on an existing track. Recreate
    // the microphone track so the selected profile is definitely applied.
    const deviceId = track?.getSettings?.().deviceId || state.inputDeviceId;
    if (state.initialized && state.room && track && deviceId) {
        await switchAudioInput(deviceId, true);
    }

    return true;
}

export function setAudioOutputVolume(value) {
    state.outputVolume = clampVolume(value);
    for (const item of state.remoteAudios.values()) {
        applyOutputSettingsToElement(item.element);
    }
    persistAudioPreferences();
    return state.outputVolume;
}

export async function setAudioOutputDevice(deviceId) {
    state.outputDeviceId = deviceId || "";
    const results = [];
    for (const item of state.remoteAudios.values()) {
        results.push(applyOutputSettingsToElement(item.element));
    }
    await Promise.all(results);
    persistAudioPreferences();
    return true;
}


export async function getAudioSettings() {
    let devices = [];
    try {
        devices = await navigator.mediaDevices?.enumerateDevices?.() || [];
    } catch {
        devices = [];
    }

    const inputs = devices
        .filter((device) => device.kind === "audioinput")
        .map((device, index) => ({
            deviceId: device.deviceId,
            label: device.label || `Microfone ${index + 1}`
        }));

    const outputs = devices
        .filter((device) => device.kind === "audiooutput")
        .map((device, index) => ({
            deviceId: device.deviceId,
            label: device.label || `Saída ${index + 1}`
        }));

    let preferencesChanged = false;
    if (state.inputDeviceId && inputs.length > 0 &&
        !inputs.some((device) => device.deviceId === state.inputDeviceId)) {
        state.inputDeviceId = "";
        preferencesChanged = true;
    }
    if (state.outputDeviceId && outputs.length > 0 &&
        !outputs.some((device) => device.deviceId === state.outputDeviceId)) {
        state.outputDeviceId = "";
        preferencesChanged = true;
    }
    if (preferencesChanged) {
        persistAudioPreferences();
    }

    return {
        inputs,
        outputs,
        inputDeviceId: state.inputDeviceId,
        outputDeviceId: state.outputDeviceId,
        inputVolume: state.inputVolume,
        outputVolume: state.outputVolume,
        noiseSuppression: state.noiseSuppression,
        echoCancellation: state.echoCancellation,
        processingIntensity: state.processingIntensity,
        rnnoiseEnabled: state.rnnoiseEnabled,
        canSelectOutput: typeof HTMLMediaElement !== "undefined" &&
            typeof HTMLMediaElement.prototype.setSinkId === "function"
    };
}

function handleMicrophoneEnded() {
    if (!state.initialized) {
        return;
    }

    const track = state.local.micTrack;
    state.local.micTrack = null;
    state.local.hasMic = false;
    state.local.micOn = false;
    stopSpeakingMonitor(true);
    void unpublishLocalTrack(track);
    stopLocalTrack(track);
    disposeMicInput();
    notifyMediaState();
    notifyError("microphone", "O microfone foi desconectado. Conecte-o novamente para falar.");
}

function startSpeakingMonitor() {
    stopSpeakingMonitor(false);

    if (!state.local.micOn || !state.local.micTrack?.mediaStreamTrack) {
        return;
    }

    try {
        if (!state.local.audioContext || state.local.audioContext.state === "closed") {
            const AudioContextCtor = window.AudioContext || window.webkitAudioContext;
            state.local.audioContext = new AudioContextCtor();
        }

        const context = state.local.audioContext;
        resumeAudioContext();
        const stream = new MediaStream([state.local.micTrack.mediaStreamTrack]);
        const source = context.createMediaStreamSource(stream);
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

            setLocalSpeaking(now - state.local.lastVoiceAt < SPEAKING_HANGOVER_MS);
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
/* Camera                                                             */
/* ------------------------------------------------------------------ */

