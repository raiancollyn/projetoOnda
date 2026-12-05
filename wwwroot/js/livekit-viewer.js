import { state } from "./livekit-shared.js";
import { syncMediaElements } from "./livekit-peers.js";
export function installViewerVisibility() {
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

export function removeViewerVisibility() {
    if (state.viewerReconnectTimer) {
        clearTimeout(state.viewerReconnectTimer);
        state.viewerReconnectTimer = null;
    }
    if (state.viewerVisibilityHandler) {
        document.removeEventListener("visibilitychange", state.viewerVisibilityHandler);
        state.viewerVisibilityHandler = null;
    }
}
