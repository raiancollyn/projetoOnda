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
    DEFAULT_VOLUME,
    REMOTE_AUDIO_ELEMENT_CLASS,
    applyOutputSettingsToElement,
    notifyAudioBlocked
} from "./livekit-shared.js";
export function handleTrackSubscribed(track, publication, participant) {
    if (!participant || !track) {
        return;
    }

    if (state.viewerMode && track.kind === "audio") {
        // Native audio is already rendering the state.room soundtrack.
        return;
    }

    const identity = participant.identity;

    if (track.kind === "video") {
        const kind = publication?.source === Track.Source.ScreenShare ? "screen" : "camera";
        const key = `${identity}:${kind}`;
        const existing = state.remoteVideos.get(key);
        if (existing?.track && existing.track !== track) {
            detachRemoteVideo(existing.track);
        }

        state.remoteVideos.set(key, {
            track,
            source: publication?.source || Track.Source.Camera,
            publication: publication || null
        });
        syncMediaElements();
        return;
    }

    if (track.kind === "audio") {
        const channel = publication?.source === Track.Source.ScreenShareAudio
            ? "screen"
            : publication?.source === Track.Source.Microphone
                ? "voice"
                : null;

        if (channel) {
            attachRemoteAudio(identity, channel, track);
        }
    }
}

export function handleTrackUnsubscribed(track, publication, participant) {
    if (!participant || !track) {
        return;
    }

    const identity = participant.identity;

    if (track.kind === "video") {
        const kind = publication?.source === Track.Source.ScreenShare ? "screen" : "camera";
        const key = `${identity}:${kind}`;
        const existing = state.remoteVideos.get(key);
        if (existing?.track === track) {
            state.remoteVideos.delete(key);
            detachRemoteVideo(track);
            syncMediaElements();
        }
        return;
    }

    if (track.kind === "audio") {
        const channel = publication?.source === Track.Source.ScreenShareAudio ? "screen" : "voice";
        removeRemoteAudio(`${identity}:${channel}`, track);
    }
}

function normalizePipPeerId(identity) {
    if (typeof identity !== "string") {
        return "";
    }
    return identity.endsWith("-viewer")
        ? identity.slice(0, -"-viewer".length)
        : identity;
}

export function setPipFocus(peerId) {
    const normalized = normalizePipPeerId(peerId);
    const selfPeerId = normalizePipPeerId(state.selfId);
    state.pipPinnedPeerId = normalized && normalized !== selfPeerId ? normalized : null;
    document.documentElement.classList.toggle("onda-pip-pinned", Boolean(state.pipPinnedPeerId));

    state.pendingPipPeerId = null;
    if (state.pipSwitchTimer) {
        clearTimeout(state.pipSwitchTimer);
        state.pipSwitchTimer = null;
    }

    if (state.pipPinnedPeerId) {
        setPipSpeaker(state.pipPinnedPeerId);
        return;
    }

    if (state.lastActivePipPeerId) {
        schedulePipSpeaker(state.lastActivePipPeerId);
        return;
    }

    const fallbackCard = Array.from(
        document.querySelectorAll(".pip-audio-card[data-peer-id]")
    ).find((card) => card.dataset.peerId !== selfPeerId);
    if (fallbackCard?.dataset.peerId) {
        setPipSpeaker(fallbackCard.dataset.peerId);
    }
}

export function handleActiveSpeakersChanged(speakers) {    const selfPeerId = normalizePipPeerId(state.selfId);
    const primary = (speakers || [])
        .map((speaker) => normalizePipPeerId(speaker?.identity))
        .find((identity) => identity && identity !== selfPeerId);
    state.lastActivePipPeerId = primary || null;

    if (state.pipPinnedPeerId) {
        setPipSpeaker(state.pipPinnedPeerId);
        return;
    }

    if (!primary) {
        state.pendingPipPeerId = null;
        if (state.pipSwitchTimer) {
            clearTimeout(state.pipSwitchTimer);
            state.pipSwitchTimer = null;
        }

        const fallbackCard = Array.from(
            document.querySelectorAll(".pip-audio-card[data-peer-id]")
        ).find((card) => card.dataset.peerId !== selfPeerId);
        if (fallbackCard?.dataset.peerId) {
            setPipSpeaker(fallbackCard.dataset.peerId);
        }
        return;
    }

    schedulePipSpeaker(primary);
}

function schedulePipSpeaker(peerId) {
    if (!peerId) {
        return;
    }

    if (peerId === state.lastPipPeerId) {
        state.pendingPipPeerId = null;
        if (state.pipSwitchTimer) {
            clearTimeout(state.pipSwitchTimer);
            state.pipSwitchTimer = null;
        }
        return;
    }

    if (peerId === state.pendingPipPeerId) {
        return;
    }

    state.pendingPipPeerId = peerId;
    if (state.pipSwitchTimer) {
        clearTimeout(state.pipSwitchTimer);
        state.pipSwitchTimer = null;
    }

    const applySpeaker = () => {
        const nextPeerId = state.pendingPipPeerId;
        state.pendingPipPeerId = null;
        state.pipSwitchTimer = null;
        if (nextPeerId) {
            setPipSpeaker(nextPeerId);
            state.lastPipSwitchAt = performance.now();
        }
    };

    const elapsed = performance.now() - state.lastPipSwitchAt;
    if (elapsed >= 1000 || !state.lastPipPeerId) {
        applySpeaker();
        return;
    }

    state.pipSwitchTimer = setTimeout(applySpeaker, 1000 - elapsed);
}

function setPipSpeaker(peerId) {
    const normalizedPeerId = normalizePipPeerId(peerId);
    if (!normalizedPeerId || normalizedPeerId === normalizePipPeerId(state.selfId)) {
        return;
    }
    peerId = normalizedPeerId;

    state.lastPipPeerId = peerId;
    ensurePipObserver();

    document.querySelectorAll(".media-tile video[data-peer-id]").forEach((video) => {
        const shell = video.closest(".media-tile-shell");
        if (shell) {
            shell.classList.toggle("is-pip-speaker", video.dataset.peerId === peerId);
        }
    });

    document.querySelectorAll(".pip-audio-card[data-peer-id]").forEach((card) => {
        card.classList.toggle("is-pip-speaker", card.dataset.peerId === peerId);
    });
}

export function ensurePipObserver() {
    if (state.pipObserver || !document.body) {
        return;
    }

    state.pipObserver = new MutationObserver(() => {
        if (state.lastPipPeerId) {
            setPipSpeaker(state.lastPipPeerId);
        }
    });
    state.pipObserver.observe(document.body, { childList: true, subtree: true });
}

export function handleParticipantDisconnected(participant) {
    if (!participant) {
        return;
    }

    const identity = participant.identity;
    const video = state.remoteVideos.get(`${identity}:camera`);
    if (video) {
        state.remoteVideos.delete(`${identity}:camera`);
        detachRemoteVideo(video.track);
    }
    const screenVideo = state.remoteVideos.get(`${identity}:screen`);
    if (screenVideo) {
        state.remoteVideos.delete(`${identity}:screen`);
        detachRemoteVideo(screenVideo.track);
    }

    removeRemoteAudio(`${identity}:voice`);
    removeRemoteAudio(`${identity}:screen`);
    syncMediaElements();
}

function detachRemoteVideo(track) {
    try {
        track.detach();
    } catch {
        // Already detached.
    }
}

function attachRemoteAudio(identity, channel, track) {
    const key = `${identity}:${channel}`;
    removeRemoteAudio(key);

    const element = document.createElement("audio");
    element.autoplay = true;
    element.playsInline = true;
    element.preload = "auto";
    element.className = REMOTE_AUDIO_ELEMENT_CLASS;
    element.setAttribute("aria-hidden", "true");
    element.style.display = "none";
    element.volume = 1;
    document.body.appendChild(element);

    try {
        track.attach(element);
        track.setVolume(getVolume(identity, channel));
        applyOutputSettingsToElement(element);
    } catch (error) {
        console.warn("Onda: could not attach remote audio", error);
    }

    state.remoteAudios.set(key, { track, element, channel });
    element.play().catch((error) => {
        if (error?.name === "NotAllowedError") {
            notifyAudioBlocked(true);
        }
    });
}

export function removeRemoteAudio(key, expectedTrack = null) {
    const item = state.remoteAudios.get(key);
    if (!item || (expectedTrack && item.track !== expectedTrack)) {
        return;
    }

    try {
        item.track.detach(item.element);
    } catch {
        // Already detached.
    }

    item.element.remove();
    state.remoteAudios.delete(key);
}

export function setPeerVolume(peerId, channel, value) {
    if (!peerId) {
        return;
    }

    const numericValue = Number(value);
    if (!Number.isFinite(numericValue)) {
        return;
    }

    const volume = Math.min(1, Math.max(0, numericValue));
    const normalizedChannel = channel === "screen" ? "screen" : "voice";
    const preferences = state.volumePreferences.get(peerId) || {
        voice: DEFAULT_VOLUME,
        screen: DEFAULT_VOLUME
    };
    preferences[normalizedChannel] = volume;
    state.volumePreferences.set(peerId, preferences);

    const item = state.remoteAudios.get(`${peerId}:${normalizedChannel}`);
    if (item) {
        item.track.setVolume(volume);
    }
}

export function getVolume(peerId, channel) {
    const preferences = state.volumePreferences.get(peerId);
    const value = Number(preferences?.[channel]);
    return Number.isFinite(value) ? Math.min(1, Math.max(0, value)) : DEFAULT_VOLUME;
}

function applyAdaptiveScreenQuality(video, publication) {
    if (!publication ||
        publication.source !== Track.Source.ScreenShare ||
        typeof publication.setVideoQuality !== "function") {
        return;
    }

    // Miniatura/rail recebem uma camada menor; a tela em foco pede a máxima.
    // O adaptiveStream continua limitando a camada pelo tamanho real do tile.
    const thumbnail = Boolean(video.closest(".media-tile.is-thumbnail, .focus-rail-item"));
    const desired = thumbnail ? VideoQuality.MEDIUM : VideoQuality.HIGH;
    if (video.__ondaScreenQuality === desired) {
        return;
    }

    try {
        publication.setVideoQuality(desired);
        video.__ondaScreenQuality = desired;
    } catch {
        // Clients antigos podem não suportar seleção manual de qualidade.
    }
}

export function syncMediaElements(force = false) {
    if (!state.initialized) {
        return;
    }

    const shouldProcess = typeof window.OndaModules?.shouldProcessStageVideo === "function"
        ? window.OndaModules.shouldProcessStageVideo
        : () => true;

    for (const video of document.querySelectorAll("video[data-peer-id]")) {
        const peerId = video.dataset.peerId;
        if (!peerId) {
            continue;
        }

        const mediaKind = video.dataset.mediaKind || "camera";
        const allowed = shouldProcess(peerId, video);
        let targetTrack = null;
        let publication = null;

        if (allowed) {
            if (peerId === state.selfId) {
                targetTrack = mediaKind === "screen"
                    ? state.local.screenVideoTrack
                    : state.local.cameraTrack;
            } else {
                const entry = state.remoteVideos.get(`${peerId}:${mediaKind}`);
                targetTrack = entry?.track || null;
                publication = entry?.publication || null;
            }
        }

        const previousTrack = video.__ondaLiveKitTrack || null;
        if (previousTrack === targetTrack && !force) {
            if (allowed && publication) {
                applyAdaptiveScreenQuality(video, publication);
            }
            continue;
        }

        if (previousTrack) {
            try {
                previousTrack.detach(video);
            } catch {
                // Already detached.
            }
            video.__ondaLiveKitTrack = null;
            video.__ondaScreenQuality = null;
            video.classList.remove("has-stream");
        }

        if (targetTrack) {
            try {
                const markReady = () => video.classList.add("has-stream");
                video.addEventListener("loadeddata", markReady, { once: true });
                video.addEventListener("playing", markReady, { once: true });
                targetTrack.attach(video);
                video.muted = true;
                video.__ondaLiveKitTrack = targetTrack;
                if (publication) {
                    applyAdaptiveScreenQuality(video, publication);
                }
                video.play().then(markReady).catch(() => {
                    // Video elements are muted; playback is normally allowed.
                });
            } catch (error) {
                console.warn("Onda: could not attach video track", error);
            }
        } else {
            video.classList.remove("has-stream");
        }
    }
}

/* ------------------------------------------------------------------ */
/* Quality                                                            */
/* ------------------------------------------------------------------ */


export async function unpublishLocalTrack(track) {
    if (!track || !state.room || !state.room.localParticipant) {
        return;
    }

    try {
        await state.room.localParticipant.unpublishTrack(track, true);
    } catch {
        // The track might already be unpublished.
    }
}

/* ------------------------------------------------------------------ */
/* Presence, lifecycle and audio unlock                               */
/* ------------------------------------------------------------------ */

