/*
 * Estado compartilhado e utilitários do modo WebRTC mesh.
 *
 * Os módulos de mídia, sinalização e ciclo de vida importam este arquivo.
 * O estado mutável fica num objeto único (`state`) porque imports ES são
 * somente leitura: cada módulo lê/escreve `state.campo`, nunca reatribui
 * um binding importado.
 */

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

export const ICE_CONFIG = {
    iceServers: [
        {
            urls: [
                "stun:stun.l.google.com:19302",
                "stun:stun1.l.google.com:19302"
            ]
        },
        { urls: "stun:stun.cloudflare.com:3478" }
    ],
    bundlePolicy: "max-bundle",
    iceCandidatePoolSize: 2
};

export const DEFAULT_VOLUME = 0.8;
export const SPEAKING_THRESHOLD = 0.023;
export const SPEAKING_HANGOVER_MS = 420;
export const HEARTBEAT_MS = 20000;
export const REMOTE_AUDIO_ELEMENT_CLASS = "onda-remote-audio";

export const state = {
    dotnetRef: null,
    roomId: "",
    selfId: "",
    presenceToken: "",
    initialized: false,
    heartbeatTimer: null,
    visibilityHandler: null,
    pageHideHandler: null,
    gestureHandler: null,
    micAcquirePromise: null,
    screenQuality: { ...DEFAULT_SCREEN_QUALITY },
    cameraQuality: { ...DEFAULT_CAMERA_QUALITY },
    peerConnectionConfig: ICE_CONFIG,

    peers: new Map(),
    pendingSignals: new Map(),
    remoteAudio: new Map(),
    volumePrefs: new Map(),

    local: createLocalState()
};

export function createLocalState() {
    return {
        audioContext: null,
        microphoneContextSource: null,
        microphoneAnalyser: null,
        speakingFrameData: null,
        speakingTimer: null,
        speaking: false,
        lastVoiceAt: 0,

        placeholderMicTrack: null,
        placeholderScreenAudioTrack: null,
        placeholderVideoTrack: null,
        placeholderCanvas: null,
        silentNodes: [],

        micStream: null,
        micTrack: null,
        micTransmitTrack: null,
        micOn: false,
        hasMic: false,

        cameraStream: null,
        cameraTrack: null,
        cameraOn: false,

        screenStream: null,
        screenVideoTrack: null,
        screenAudioTrack: null,
        screenOn: false,
        screenWithAudio: false,

        presentationStream: null,
        presentationKind: null,

        cameraBusy: false,
        screenBusy: false,
        audioBlocked: false
    };
}

export function getAudioContext() {
    if (!state.local.audioContext || state.local.audioContext.state === "closed") {
        const AudioContextCtor = window.AudioContext || window.webkitAudioContext;
        if (!AudioContextCtor) {
            throw new Error("Web Audio API indisponível");
        }

        state.local.audioContext = new AudioContextCtor();
    }

    return state.local.audioContext;
}

export function resumeAudioContexts() {
    if (state.local.audioContext && state.local.audioContext.state === "suspended") {
        state.local.audioContext.resume().catch(() => {
            // Another user gesture will retry.
        });
    }
}

export function cssEscape(value) {
    if (window.CSS && typeof window.CSS.escape === "function") {
        return window.CSS.escape(value);
    }

    return String(value).replace(/"/g, '\\"');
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
    if (!state.initialized) {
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
        case "OverconstrainedError":
            return "O microfone encontrado não atende aos requisitos do navegador.";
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
        case "OverconstrainedError":
            return "A câmera encontrada não atende aos requisitos do navegador.";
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
        case "InvalidStateError":
            return "A tela não pôde ser compartilhada agora. Tente novamente.";
        default:
            return "Não foi possível compartilhar a tela. Verifique as permissões do navegador.";
    }
}

export function stopTrack(track) {
    if (!track) {
        return;
    }

    try {
        track.stop();
    } catch {
        // Already stopped.
    }
}
