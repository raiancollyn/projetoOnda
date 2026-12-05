import { state, persistAudioPreferences } from "./livekit-shared.js";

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

export async function connectRnnoise(input) {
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

export function disconnectRnnoise(input) {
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
