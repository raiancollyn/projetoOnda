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
    HEARTBEAT_MS,
    createLocalState,
    buildCustomIceServers,
    normalizeScreenQuality,
    normalizeCameraQuality,
    resumeAudioContext,
    notify,
    notifyMediaState,
    notifyError,
    notifyAudioBlocked,
    stopLocalTrack
} from "./livekit-shared.js";
import {
    acquireMicrophone,
    disposeMicInput,
    stopSpeakingMonitor
} from "./livekit-audio.js";
import { toggleCamera } from "./livekit-camera.js";
import {
    ensurePipObserver,
    handleActiveSpeakersChanged,
    handleParticipantDisconnected,
    handleTrackSubscribed,
    handleTrackUnsubscribed,
    removeRemoteAudio,
    syncMediaElements,
    unpublishLocalTrack
} from "./livekit-peers.js";
export async function initialize(ref, roomCode, guestId, config = {}) {
    if (state.initialized) {
        await disposeRoom();
    }

    state.dotnetRef = ref;
    state.roomId = roomCode || "";
    state.selfId = guestId || "";
    state.presenceToken = config?.presenceToken || "";
    state.viewerMode = Boolean(config?.viewerMode);
    state.viewerUrl = config?.livekitUrl || "";
    state.viewerToken = config?.livekitToken || "";
    state.quality = normalizeScreenQuality(config?.quality);
    state.cameraQuality = normalizeCameraQuality(config?.cameraQuality);
    state.local = createLocalState();
    state.initialized = true;
    state.reconnectInProgress = false;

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

    if (!config.livekitUrl || !config.livekitToken) {
        notifyError("connection", "O servidor de mídia SFU não está configurado.");
        return false;
    }

    setupHeartbeat();
    setupPageLifecycle();
    installGestureUnlock();

    if (state.viewerMode) {
        stopHeartbeat();
        installViewerVisibility();
    }

    state.connectUrl = config.livekitUrl;
    state.connectToken = config.livekitToken;
    state.connectRtcConfig = (() => {
        const customIceServers = buildCustomIceServers(config.iceServers);
        return customIceServers.length > 0 ? { iceServers: customIceServers } : null;
    })();

    try {
        await openRoom();
    } catch (error) {
        console.warn("Onda: LiveKit connection failed", error);
        notifyError(
            "connection",
            "Não foi possível conectar ao servidor de mídia. O chat e a lista de pessoas continuam funcionando."
        );
        return false;
    }

    if (!state.viewerMode) {
        notifyAudioBlocked(!state.room.canPlaybackAudio);
    }

    // Let the state.room paint before the browser permission prompt appears.
    if (!state.viewerMode) {
        window.setTimeout(() => {
            if (state.initialized && state.room) {
                void acquireMicrophone(true);
            }
        }, 220);
    }

    return true;
}

function bindRoomEvents(activeRoom) {    activeRoom.on(RoomEvent.TrackSubscribed, handleTrackSubscribed);
    activeRoom.on(RoomEvent.TrackUnsubscribed, handleTrackUnsubscribed);
    activeRoom.on(RoomEvent.ParticipantDisconnected, handleParticipantDisconnected);
    activeRoom.on(RoomEvent.ActiveSpeakersChanged, handleActiveSpeakersChanged);
    ensurePipObserver();
    activeRoom.on(RoomEvent.AudioPlaybackStatusChanged, () => {
        if (!state.initialized || !state.room) {
            return;
        }

        notifyAudioBlocked(!state.room.canPlaybackAudio);
    });
    activeRoom.on(RoomEvent.Reconnecting, () => {
        state.reconnectInProgress = true;
        notify("OnMediaReconnecting");
    });
    activeRoom.on(RoomEvent.Reconnected, () => {
        state.reconnectInProgress = false;
        notify("OnMediaRecovered", null);
    });
    activeRoom.on(RoomEvent.Disconnected, (reason) => {
        state.reconnectInProgress = false;
        if (!state.initialized || state.intentionalViewerReconnect || state.replacingRoom) {
            return;
        }

        const intent = {
            mic: Boolean(state.local.micOn),
            camera: Boolean(state.local.cameraOn),
            screen: Boolean(state.local.screenOn)
        };

        disposeLocalTracks();
        resetLocalMediaState();

        if (reason === "duplicate_identity") {
            notifyError(
                "connection",
                "Esta sessão foi aberta em outra janela. A chamada foi desconectada."
            );
            return;
        }

        if (state.viewerMode) {
            return;
        }

        scheduleReconnect(intent);
    });
}

async function openRoom() {
    await disposeRoomInstance();

    state.room = new Room({
        adaptiveStream: true,
        dynacast: true,
        disconnectOnPageLeave: true,
        stopLocalTrackOnUnpublish: true,
        audioCaptureDefaults: {
            echoCancellation: state.echoCancellation,
            noiseSuppression: state.noiseSuppression,
            autoGainControl: state.processingIntensity !== "aggressive"
        },
        videoCaptureDefaults: {
            resolution: { width: 1280, height: 720, frameRate: 30 }
        },
        publishDefaults: {
            simulcast: true,
            videoEncoding: {
                maxBitrate: 1_500_000,
                maxFramerate: 30
            },
            screenShareEncoding: {
                maxBitrate: state.quality.bitrateKbps * 1000,
                maxFramerate: state.quality.frameRate,
                priority: "high"
            }
        }
    });

    bindRoomEvents(state.room);

    const connectOptions = { autoSubscribe: true };
    if (state.connectRtcConfig) {
        connectOptions.rtcConfig = state.connectRtcConfig;
    }

    await state.room.connect(state.connectUrl, state.connectToken, connectOptions);
    return state.room;
}

function disposeLocalTracks() {
    stopLocalTrack(state.local.micTrack);
    disposeMicInput();
    state.local.micTrack = null;

    stopLocalTrack(state.local.cameraTrack);
    state.local.cameraTrack = null;

    stopLocalTrack(state.local.screenVideoTrack);
    state.local.screenVideoTrack = null;

    stopLocalTrack(state.local.screenAudioTrack);
    state.local.screenAudioTrack = null;

    state.local.presentationTrack = null;
    state.local.presentationKind = null;
    state.local.hasMic = false;
    stopSpeakingMonitor(false);
}

function scheduleReconnect(intent) {
    if (!state.connectUrl || !state.connectToken || state.reconnecting) {
        return;
    }

    // O SDK emite Disconnected mais de uma vez. O guarda acima evita que o
    // segundo evento sobrescreva a intencao (mic/camera) com o estado zerado.
    state.reconnecting = true;
    state.reconnectIntent = intent || { mic: false, camera: false, screen: false };
    state.reconnectAttempts = 0;
    notify("OnMediaReconnecting");
    void attemptReconnect();
}

/**
 * Fecha a Room anterior antes de criar outra. Sem isso o RTCEngine antigo
 * continua tentando reconectar em segundo plano e varias sessoes disputam a
 * mesma identidade no LiveKit, o que impede a recuperacao.
 */
async function disposeRoomInstance() {
    const stale = state.room;
    state.room = null;
    if (!stale) {
        return;
    }

    state.replacingRoom = true;
    try {
        stale.removeAllListeners();
    } catch {
        // Ignore.
    }

    try {
        await stale.disconnect();
    } catch {
        // Already closed.
    } finally {
        state.replacingRoom = false;
    }
}

async function attemptReconnect() {
    state.reconnectTimer = null;
    if (!state.initialized || !state.connectUrl || !state.connectToken) {
        return;
    }

    state.reconnectAttempts += 1;
    try {
        await openRoom();
        state.reconnectInProgress = false;
        state.reconnectAttempts = 0;

        const intent = state.reconnectIntent || {};
        state.reconnectIntent = null;
        state.reconnecting = false;

        if (intent.mic) {
            await acquireMicrophone(true);
        }
        if (intent.camera) {
            await toggleCamera();
        }

        notifyMediaState();
        notify(
            "OnMediaRecovered",
            intent.screen
                ? "Conexão restabelecida. Compartilhe a tela novamente."
                : "Conexão com o servidor de mídia restabelecida."
        );
    } catch (error) {
        if (!state.initialized) {
            return;
        }

        console.warn("Onda: LiveKit reconnect attempt failed", error);
        await disposeRoomInstance();
        const delay = Math.min(15000, 1000 * Math.pow(1.7, Math.min(state.reconnectAttempts, 8)));
        state.reconnectTimer = window.setTimeout(() => {
            void attemptReconnect();
        }, delay);
    }
}

export async function disposeRoom() {
    state.initialized = false;
    if (state.reconnectTimer) {
        window.clearTimeout(state.reconnectTimer);
        state.reconnectTimer = null;
    }
    state.reconnectIntent = null;
    state.reconnecting = false;
    state.connectToken = "";
    stopHeartbeat();
    removePageLifecycle();
    removeGestureUnlock();
    stopSpeakingMonitor(false);

    if (state.pipObserver) {
        state.pipObserver.disconnect();
        state.pipObserver = null;
    }
    state.lastPipPeerId = null;
    state.pendingPipPeerId = null;
    if (state.pipSwitchTimer) {
        clearTimeout(state.pipSwitchTimer);
        state.pipSwitchTimer = null;
    }
    state.lastPipSwitchAt = 0;

    for (const key of Array.from(state.remoteAudios.keys())) {
        removeRemoteAudio(key);
    }

    for (const entry of Array.from(state.remoteVideos.values())) {
        try {
            entry.track.detach();
        } catch {
            // Already detached.
        }
    }
    state.remoteVideos.clear();

    for (const video of document.querySelectorAll("video[data-peer-id]")) {
        const track = video.__ondaLiveKitTrack;
        if (track) {
            try {
                track.detach(video);
            } catch {
                // Already detached.
            }
            video.__ondaLiveKitTrack = null;
        }
    }

    await unpublishLocalTrack(state.local.screenAudioTrack);
    await unpublishLocalTrack(state.local.screenVideoTrack);
    await unpublishLocalTrack(state.local.cameraTrack);
    await unpublishLocalTrack(state.local.micTrack);

    stopLocalTrack(state.local.screenAudioTrack);
    stopLocalTrack(state.local.screenVideoTrack);
    stopLocalTrack(state.local.cameraTrack);
    stopLocalTrack(state.local.micTrack);
    disposeMicInput();

    if (state.local.audioContext && state.local.audioContext.state !== "closed") {
        try {
            state.local.audioContext.close();
        } catch {
            // Already closed.
        }
    }

    if (state.room) {
        try {
            state.room.removeAllListeners();
            await state.room.disconnect();
        } catch {
            // Connection already gone.
        }
    }

    state.room = null;
    state.local = createLocalState();
    state.micAcquirePromise = null;
    state.dotnetRef = null;
    state.roomId = "";
    state.selfId = "";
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

function installViewerVisibility() {
    removeViewerVisibility();
    state.viewerVisibilityHandler = () => {
        if (!state.initialized) {
            return;
        }

        const videos = Array.from(document.querySelectorAll("video[data-peer-id]"));
        if (document.visibilityState !== "visible") {
            if (state.viewerReconnectTimer) {
                clearTimeout(state.viewerReconnectTimer);
                state.viewerReconnectTimer = null;
            }
            for (const video of videos) {
                video.pause();
                video.classList.remove("has-stream");
            }
            return;
        }

        syncMediaElements(true);
        if (state.room && state.room.state === "disconnected" && state.viewerUrl && state.viewerToken) {
            state.room.connect(state.viewerUrl, state.viewerToken, { autoSubscribe: true })
                .then(() => {
                    syncMediaElements(true);
                    for (const video of videos) {
                        video.play()
                            .then(() => video.classList.add("has-stream"))
                            .catch(() => { });
                    }
                    state.viewerReconnectTimer = setTimeout(ensureViewerVideoAfterResume, 1200);
                })
                .catch(() => {
                    // The next resume will retry.
                });
            return;
        }

        for (const video of videos) {
            video.play()
                .then(() => video.classList.add("has-stream"))
                .catch(() => {
                    // The track may be waiting for a new subscription.
                });
        }

        if (state.viewerReconnectTimer) {
            clearTimeout(state.viewerReconnectTimer);
        }
        state.viewerReconnectTimer = setTimeout(ensureViewerVideoAfterResume, 1200);
    };
    document.addEventListener("visibilitychange", state.viewerVisibilityHandler);
}

async function ensureViewerVideoAfterResume() {
    state.viewerReconnectTimer = null;
    if (!state.initialized || !state.viewerMode || !state.room || !state.viewerUrl || !state.viewerToken) {
        return;
    }

    const videos = Array.from(document.querySelectorAll("video[data-peer-id]"));
    const missingVideo = videos.some((video) =>
        !video.__ondaLiveKitTrack ||
        !video.srcObject ||
        video.videoWidth === 0 ||
        video.readyState < 2
    );
    if (!missingVideo) {
        return;
    }

    if (state.intentionalViewerReconnect || state.reconnectInProgress) {
        return;
    }

    state.intentionalViewerReconnect = true;
    try {
        try {
            await state.room.disconnect();
        } catch {
            // The old connection may already be closed.
        }

        await new Promise((resolve) => setTimeout(resolve, 250));

        for (const video of videos) {
            if (video.__ondaLiveKitTrack) {
                try {
                    video.__ondaLiveKitTrack.detach(video);
                } catch {
                    // Already detached.
                }
            }
            video.__ondaLiveKitTrack = null;
            video.classList.remove("has-stream");
        }
        state.remoteVideos.clear();

        await state.room.connect(state.viewerUrl, state.viewerToken, { autoSubscribe: true });
        syncMediaElements(true);
        for (const video of videos) {
            video.play()
                .then(() => video.classList.add("has-stream"))
                .catch(() => { });
        }
    } catch (error) {
        console.warn("Onda: viewer reconnect after resume failed", error);
    } finally {
        state.intentionalViewerReconnect = false;
    }
}

function removeViewerVisibility() {
    if (state.viewerReconnectTimer) {
        clearTimeout(state.viewerReconnectTimer);
        state.viewerReconnectTimer = null;
    }
    if (state.viewerVisibilityHandler) {
        document.removeEventListener("visibilitychange", state.viewerVisibilityHandler);
        state.viewerVisibilityHandler = null;
    }
}

function sendHeartbeat() {
    if (!state.initialized || !state.roomId || !state.selfId || state.viewerMode) {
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
        // The next heartbeat will retry.
    });
}

function sendLeaveBeacon() {
    if (!state.roomId || !state.selfId || state.viewerMode) {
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
        // Stale-presence cleanup is the fallback.
    }
}

function installGestureUnlock() {
    removeGestureUnlock();
    state.gestureHandler = () => {
        resumeAudioContext();
        playAllRemoteAudio();
        if (state.room && !state.room.canPlaybackAudio) {
            state.room.startAudio()
                .then(() => notifyAudioBlocked(false))
                .catch(() => notifyAudioBlocked(true));
        }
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

export async function resumeAudioPlayback() {
    resumeAudioContext();
    if (state.room) {
        try {
            await state.room.startAudio();
        } catch {
            // The banner remains visible.
        }
    }

    await playAllRemoteAudio();
}


async function playAllRemoteAudio() {
    let blocked = false;
    for (const item of state.remoteAudios.values()) {
        try {
            await item.element.play();
        } catch (error) {
            if (error?.name === "NotAllowedError") {
                blocked = true;
            }
        }
    }

    if (state.room) {
        blocked = blocked || !state.room.canPlaybackAudio;
    }

    notifyAudioBlocked(blocked);
}

/* ------------------------------------------------------------------ */
/* Microphone                                                         */
/* ------------------------------------------------------------------ */


function resetLocalMediaState() {
    state.local.micOn = false;
    state.local.cameraOn = false;
    state.local.screenOn = false;
    state.local.screenWithAudio = false;
    state.local.presentationTrack = null;
    state.local.presentationKind = null;
    stopSpeakingMonitor(true);
    notifyMediaState();
    syncMediaElements();
}

