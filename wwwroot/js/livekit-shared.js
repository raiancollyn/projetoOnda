/*
 * Estado compartilhado do modo LiveKit/SFU.
 *
 * Cada módulo lê/escreve `state.campo`; imports ES não podem reatribuir
 * bindings, então o estado mutável vive num objeto único.
 */

export const DEFAULT_VOLUME = 0.8;
export const SPEAKING_THRESHOLD = 0.023;
export const SPEAKING_HANGOVER_MS = 420;
export const HEARTBEAT_MS = 20000;
export const REMOTE_AUDIO_ELEMENT_CLASS = "onda-remote-audio";

export const DEFAULT_SCREEN_QUALITY = Object.freeze({
    preset: "balanced",
    height: 1080,
    width: 1920,
    frameRate: 30,
    bitrateKbps: 5000,
    codec: "auto",
    contentMode: "detail"
});

export const DEFAULT_CAMERA_QUALITY = Object.freeze({
    height: 720,
    width: 1280,
    frameRate: 30,
    bitrateKbps: 1500
});

const AUDIO_PREFS_KEY = "onda.audio.web";
const storedAudioPreferences = readAudioPreferences();

export const state = {
    dotnetRef: null,
    room: null,
    initialized: false,
    viewerMode: false,
    viewerUrl: "",
    viewerToken: "",
    roomId: "",
    selfId: "",
    presenceToken: "",
    reconnectInProgress: false,
    connectUrl: "",
    connectToken: "",
    connectRtcConfig: null,
    reconnectTimer: null,
    reconnectAttempts: 0,
    reconnectIntent: null,
    replacingRoom: false,
    reconnecting: false,
    heartbeatTimer: null,
    visibilityHandler: null,
    pageHideHandler: null,
    gestureHandler: null,
    viewerVisibilityHandler: null,
    viewerReconnectTimer: null,
    intentionalViewerReconnect: false,
    pipObserver: null,
    lastPipPeerId: null,
    pendingPipPeerId: null,
    pipSwitchTimer: null,
    lastPipSwitchAt: 0,
    pipPinnedPeerId: null,
    lastActivePipPeerId: null,
    micAcquirePromise: null,
    cameraBusy: false,
    screenBusy: false,
    quality: { ...DEFAULT_SCREEN_QUALITY },
    cameraQuality: { ...DEFAULT_CAMERA_QUALITY },

    remoteVideos: new Map(),
    remoteAudios: new Map(),
    volumePreferences: new Map(),

    inputDeviceId: storedAudioPreferences.inputDeviceId,
    outputDeviceId: storedAudioPreferences.outputDeviceId,
    inputVolume: storedAudioPreferences.inputVolume,
    outputVolume: storedAudioPreferences.outputVolume,
    noiseSuppression: storedAudioPreferences.noiseSuppression,
    echoCancellation: storedAudioPreferences.echoCancellation,
    processingIntensity: storedAudioPreferences.processingIntensity,
    rnnoiseEnabled: storedAudioPreferences.rnnoiseEnabled,
    rnnoiseModulePromise: null,
    rnnoiseWorkletReady: new WeakSet(),

    local: createLocalState()
};

export function readAudioPreferences() {
    const fallback = {
        inputDeviceId: "",
        outputDeviceId: "",
        inputVolume: 1,
        outputVolume: 1,
        noiseSuppression: true,
        echoCancellation: true,
        processingIntensity: "standard",
        rnnoiseEnabled: false
    };

    try {
        const parsed = JSON.parse(localStorage.getItem(AUDIO_PREFS_KEY) || "null");
        if (!parsed || typeof parsed !== "object") {
            return fallback;
        }

        const clamp = (value) => {
            const number = Number(value);
            return Number.isFinite(number) ? Math.min(1, Math.max(0, number)) : 1;
        };

        return {
            inputDeviceId: typeof parsed.inputDeviceId === "string" ? parsed.inputDeviceId : "",
            outputDeviceId: typeof parsed.outputDeviceId === "string" ? parsed.outputDeviceId : "",
            inputVolume: clamp(parsed.inputVolume),
            outputVolume: clamp(parsed.outputVolume),
            noiseSuppression: parsed.noiseSuppression !== false,
            echoCancellation: parsed.echoCancellation !== false,
            processingIntensity: ["soft", "standard", "aggressive"].includes(parsed.processingIntensity)
                ? parsed.processingIntensity
                : "standard",
            rnnoiseEnabled: parsed.rnnoiseEnabled === true
        };
    } catch {
        return fallback;
    }
}

export function persistAudioPreferences() {
    try {
        localStorage.setItem(AUDIO_PREFS_KEY, JSON.stringify({
            inputDeviceId: state.inputDeviceId,
            outputDeviceId: state.outputDeviceId,
            inputVolume: state.inputVolume,
            outputVolume: state.outputVolume,
            noiseSuppression: state.noiseSuppression,
            echoCancellation: state.echoCancellation,
            processingIntensity: state.processingIntensity,
            rnnoiseEnabled: state.rnnoiseEnabled
        }));
    } catch {
        // Private mode may block persistence.
    }
}

export function createLocalState() {
    return {
        audioContext: null,
        microphoneContextSource: null,
        microphoneAnalyser: null,
        speakingFrameData: null,
        speakingTimer: null,
        speaking: false,
        lastVoiceAt: 0,

        micTrack: null,
        micOn: false,
        hasMic: false,
        micInput: null,
        micDeviceId: "",

        cameraTrack: null,
        cameraOn: false,

        screenVideoTrack: null,
        screenAudioTrack: null,
        screenOn: false,
        screenWithAudio: false,

        presentationTrack: null,
        presentationKind: null,
        audioBlocked: false
    };
}

export function buildCustomIceServers(iceServers) {
    if (!Array.isArray(iceServers)) {
        return [];
    }

    const normalized = iceServers
        .filter((server) => server && Array.isArray(server.urls) && server.urls.length > 0)
        .map((server) => {
            const entry = { urls: server.urls };
            if (server.username) {
                entry.username = server.username;
            }
            if (server.credential) {
                entry.credential = server.credential;
            }
            return entry;
        });

    const hasTurn = normalized.some((server) =>
        server.urls.some((url) => /^turns?:/i.test(url))
    );

    // Without an explicitly configured TURN, keep the ICE servers that the
    // LiveKit server provides (including LiveKit's own optional TURN).
    return hasTurn ? normalized : [];
}

export function normalizeScreenQuality(value) {
    const input = value && typeof value === "object" ? value : {};
    const height = Number(input.height);
    const frameRate = Number(input.frameRate);
    const bitrateKbps = Number(input.bitrateKbps);
    const width = Number(input.width);
    const codec = String(input.codec || "auto").toLowerCase();
    const contentMode = String(input.contentMode || "detail").toLowerCase();
    const normalizedHeight = [720, 1080, 1440, 2160].includes(height) ? height : 1080;

    return {
        preset: typeof input.preset === "string" ? input.preset : "custom",
        height: normalizedHeight,
        width: width > 0 ? Math.round(width) : Math.round(normalizedHeight * 16 / 9 / 2) * 2,
        frameRate: frameRate >= 10 && frameRate <= 60 ? Math.round(frameRate) : 30,
        bitrateKbps: Math.min(20000, Math.max(800, Number.isFinite(bitrateKbps) ? bitrateKbps : 5000)),
        codec: ["vp8", "vp9", "h264", "av1"].includes(codec) ? codec : "auto",
        contentMode: contentMode === "motion" ? "motion" : "detail"
    };
}

export function normalizeCameraQuality(value) {
    const input = value && typeof value === "object" ? value : {};
    const height = Number(input.height);
    const frameRate = Number(input.frameRate);
    const bitrateKbps = Number(input.bitrateKbps);
    const width = Number(input.width);
    const normalizedHeight = [480, 720, 1080, 1440, 2160].includes(height) ? height : 720;

    return {
        height: normalizedHeight,
        width: width > 0 ? Math.round(width) : Math.round(normalizedHeight * 16 / 9 / 2) * 2,
        frameRate: frameRate >= 10 && frameRate <= 60 ? Math.round(frameRate) : 30,
        bitrateKbps: Math.min(12000, Math.max(300, Number.isFinite(bitrateKbps) ? bitrateKbps : 1500))
    };
}

export function resumeAudioContext() {
    if (state.local.audioContext && state.local.audioContext.state === "suspended") {
        state.local.audioContext.resume().catch(() => {
            // A future gesture will retry.
        });
    }
}

export function applyOutputSettingsToElement(element) {
    if (!element) {
        return Promise.resolve();
    }

    element.volume = state.outputVolume;
    if (state.outputDeviceId && typeof element.setSinkId === "function") {
        return element.setSinkId(state.outputDeviceId).catch(() => {
            // The saved device may have been disconnected. Fall back to the
            // system default and stop persisting the stale id.
            state.outputDeviceId = "";
            persistAudioPreferences();
            return element.setSinkId("").catch(() => { });
        });
    }

    return Promise.resolve();
}

export function notify(method, ...args) {
    if (!state.dotnetRef) {
        return;
    }

    state.dotnetRef.invokeMethodAsync(method, ...args).catch(() => {
        // The Blazor circuit may be reconnecting or gone.
    });
}

export function notifyMediaState() {
    if (!state.initialized || state.viewerMode) {
        return;
    }

    notify(
        "OnLocalMediaStateChanged",
        Boolean(state.local.micOn),
        Boolean(state.local.hasMic),
        Boolean(state.local.cameraOn),
        Boolean(state.local.screenOn),
        Boolean(state.local.screenWithAudio)
    );
}

export function notifyError(context, message) {
    notify("OnMediaError", context, message);
}

export function notifyAudioBlocked(blocked) {
    if (state.viewerMode) {
        return;
    }

    if (state.local.audioBlocked !== blocked) {
        state.local.audioBlocked = blocked;
        notify("OnAudioPlaybackBlocked", blocked);
    }
}

export function stopLocalTrack(track) {
    if (!track) {
        return;
    }

    try {
        track.stop();
    } catch {
        // Already stopped.
    }
}

export function microphoneErrorMessage(error) {
    switch (error?.name) {
        case "NotAllowedError":
        case "SecurityError":
            return "Permissão de microfone negada. Autorize o acesso no navegador e tente novamente.";
        case "NotFoundError":
        case "DevicesNotFoundError":
            return "Nenhum microfone foi encontrado neste dispositivo.";
        case "NotReadableError":
        case "TrackStartError":
            return "Não foi possível acessar o microfone. Ele pode estar em uso por outro app.";
        default:
            return "Não foi possível acessar o microfone. Verifique as permissões do navegador.";
    }
}

export function cameraErrorMessage(error) {
    switch (error?.name) {
        case "NotAllowedError":
        case "SecurityError":
            return "Permissão de câmera negada. Autorize o acesso no navegador e tente novamente.";
        case "NotFoundError":
        case "DevicesNotFoundError":
            return "Nenhuma câmera foi encontrada neste dispositivo.";
        case "NotReadableError":
        case "TrackStartError":
            return "Não foi possível acessar a câmera. Ela pode estar em uso por outro app.";
        default:
            return "Não foi possível abrir a câmera. Verifique as permissões do navegador.";
    }
}

export function screenErrorMessage(error) {
    switch (error?.name) {
        case "NotSupportedError":
            return "Este navegador não oferece compartilhamento de tela.";
        case "NotReadableError":
            return "Não foi possível capturar a tela. Feche outros apps que possam estar usando a captura.";
        default:
            return "Não foi possível compartilhar a tela. Verifique as permissões do navegador.";
    }
}
