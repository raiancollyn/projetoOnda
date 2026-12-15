import {
    state,
    HEARTBEAT_MS,
    createLocalState,
    resumeAudioContexts,
    notifyError,
    stopTrack
} from "./webrtc-shared.js";
import {
    normalizeScreenQuality,
    normalizeCameraQuality,
    buildPeerConnectionConfig,
    measureConnectionQuality
} from "./webrtc-quality.js";
import {
    acquireMicrophone,
    createPlaceholderMedia,
    stopSpeakingMonitor
} from "./webrtc-media.js";
import {
    closePeer,
    removeRemoteAudio,
    playAllRemoteAudio,
    syncMediaElements
} from "./webrtc-peers.js";
import { detectPreferredHardwareCodec } from "./codec-support.js";

let stageRefreshHook = null;
export function initialize(ref, room, guestId, config = {}) {
    if (state.initialized) {
        disposeRoom();
    }

    state.dotnetRef = ref;
    state.roomId = room || "";
    state.selfId = guestId || "";
    state.presenceToken = config?.presenceToken || "";
    state.screenQuality = normalizeScreenQuality(config?.quality);
    state.cameraQuality = normalizeCameraQuality(config?.cameraQuality);
    state.peerConnectionConfig = buildPeerConnectionConfig(config?.iceServers);
    state.local = createLocalState();
    state.initialized = true;

    void detectPreferredHardwareCodec();
    stageRefreshHook = () => {
        syncMediaElements();
    };
    const ondaModules = window.OndaModules = window.OndaModules || {};
    ondaModules.refreshStageVideos = stageRefreshHook;

    if (!state.roomId || !state.selfId) {
        notifyError("connection", "Não foi possível identificar esta sala.");
        return false;
    }

    if (!window.isSecureContext) {
        notifyError(
            "secure-context",
            "Áudio e vídeo precisam de uma conexão segura (HTTPS ou localhost). O chat continua funcionando."
        );
    }

    try {
        createPlaceholderMedia();
    } catch (error) {
        console.warn("Onda: placeholder media could not be created", error);
    }

    setupHeartbeat();
    setupPageLifecycle();
    installGestureUnlock();
    startQualityReporter();

    // Let the room paint before the browser permission prompt appears.
    window.setTimeout(() => {
        if (state.initialized) {
            void acquireMicrophone(true);
        }
    }, 180);

    return true;
}

export function disposeRoom() {
    state.initialized = false;
    if (window.OndaModules?.refreshStageVideos === stageRefreshHook) {
        window.OndaModules.refreshStageVideos = null;
    }
    stageRefreshHook = null;
    stopQualityReporter();
    stopHeartbeat();
    removePageLifecycle();
    removeGestureUnlock();
    stopSpeakingMonitor(false);

    for (const peerId of Array.from(state.peers.keys())) {
        closePeer(peerId);
    }

    for (const key of Array.from(state.remoteAudio.keys())) {
        removeRemoteAudio(key);
    }

    stopTrack(state.local.cameraTrack);
    stopTrack(state.local.screenVideoTrack);
    stopTrack(state.local.screenAudioTrack);
    stopTrack(state.local.micTrack);
    stopTrack(state.local.placeholderMicTrack);
    stopTrack(state.local.placeholderScreenAudioTrack);
    stopTrack(state.local.placeholderVideoTrack);

    for (const node of state.local.silentNodes) {
        try {
            node.stop?.();
        } catch {
            // Already stopped.
        }
    }

    state.local.cameraStream = null;
    state.local.screenStream = null;
    state.local.presentationStream = null;
    state.local.presentationKind = null;

    if (state.local.audioContext) {
        try {
            state.local.audioContext.close();
        } catch {
            // Already closed.
        }
    }

    state.local = createLocalState();
    state.micAcquirePromise = null;
    state.dotnetRef = null;
    state.roomId = "";
    state.selfId = "";
}

/* ------------------------------------------------------------------ */
/* Presence                                                           */
/* ------------------------------------------------------------------ */

let qualityTimer = null;
let lastQuality = "";

function startQualityReporter() {
    stopQualityReporter();
    lastQuality = "";
    qualityTimer = window.setInterval(async () => {
        if (!state.initialized || !state.dotnetRef) {
            return;
        }

        const quality = await measureConnectionQuality();
        if (quality === lastQuality) {
            return;
        }

        lastQuality = quality;
        state.dotnetRef
            .invokeMethodAsync("OnConnectionQuality", quality)
            .catch(() => {
                // O circuito pode ter caído.
            });
    }, 8000);
}

function stopQualityReporter() {
    if (qualityTimer) {
        window.clearInterval(qualityTimer);
        qualityTimer = null;
    }

    lastQuality = "";
}

function setupHeartbeat() {
    stopHeartbeat();
    sendHeartbeat();
    state.heartbeatTimer = window.setInterval(sendHeartbeat, HEARTBEAT_MS);

    state.visibilityHandler = () => {
        if (document.visibilityState === "visible" && state.initialized) {
            sendHeartbeat();
        }
    };
    document.addEventListener("visibilitychange", state.visibilityHandler);
}

function stopHeartbeat() {
    if (state.heartbeatTimer) {
        window.clearInterval(state.heartbeatTimer);
        state.heartbeatTimer = null;
    }

    if (state.visibilityHandler) {
        document.removeEventListener("visibilitychange", state.visibilityHandler);
        state.visibilityHandler = null;
    }
}

function setupPageLifecycle() {
    removePageLifecycle();
    state.pageHideHandler = (event) => {
        if (event.persisted || !state.initialized) {
            return;
        }

        stopHeartbeat();
        sendLeaveBeacon();
    };
    window.addEventListener("pagehide", state.pageHideHandler);
}

function removePageLifecycle() {
    if (state.pageHideHandler) {
        window.removeEventListener("pagehide", state.pageHideHandler);
        state.pageHideHandler = null;
    }
}

function sendHeartbeat() {
    if (!state.initialized || !state.roomId || !state.selfId) {
        return;
    }

    fetch("/api/presence/heartbeat", {
        method: "POST",
        headers: {
            "Content-Type": "application/json",
            "X-Onda-Presence-Token": state.presenceToken
        },
        body: JSON.stringify({ roomId: state.roomId, guestId: state.selfId, token: state.presenceToken }),
        cache: "no-store",
        keepalive: true
    }).catch(() => {
        // Presence recovers on the next heartbeat.
    });
}

function sendLeaveBeacon() {
    if (!state.roomId || !state.selfId) {
        return;
    }

    const payload = JSON.stringify({ roomId: state.roomId, guestId: state.selfId, token: state.presenceToken });
    try {
        // text/plain é um tipo safelisted: o navegador entrega o beacon mesmo
        // quando o processo da página termina ao fechar a janela.
        const sent = navigator.sendBeacon(
            "/api/presence/leave",
            new Blob([payload], { type: "text/plain" }));
        if (!sent) {
            void fetch("/api/presence/leave", {
                method: "POST",
                headers: { "Content-Type": "application/json" },
                body: payload,
                keepalive: true
            }).catch(() => {
                // O expurgo de presença expirada cobre a falha.
            });
        }
    } catch {
        // The connection teardown and stale-presence cleanup are the fallback.
    }
}

/* ------------------------------------------------------------------ */
/* Placeholder media and audio context                                */
/* ------------------------------------------------------------------ */


function installGestureUnlock() {
    removeGestureUnlock();
    state.gestureHandler = () => {
        resumeAudioContexts();
        void playAllRemoteAudio();
    };

    document.addEventListener("pointerdown", state.gestureHandler, { capture: true, passive: true });
    document.addEventListener("keydown", state.gestureHandler, { capture: true });
}

function removeGestureUnlock() {
    if (!state.gestureHandler) {
        return;
    }

    document.removeEventListener("pointerdown", state.gestureHandler, { capture: true });
    document.removeEventListener("keydown", state.gestureHandler, { capture: true });
    state.gestureHandler = null;
}

/* ------------------------------------------------------------------ */
/* Microphone                                                         */
/* ------------------------------------------------------------------ */

