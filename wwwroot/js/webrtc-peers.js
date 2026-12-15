import {
    state,
    DEFAULT_VOLUME,
    REMOTE_AUDIO_ELEMENT_CLASS,
    cssEscape,
    resumeAudioContexts,
    notify,
    notifyError
} from "./webrtc-shared.js";
import {
    applyPreferredVideoCodec,
    applyVideoSenderParameters
} from "./webrtc-quality.js";
export async function connectPeer(peerId) {
    if (!state.initialized || !peerId || peerId === state.selfId || state.peers.has(peerId)) {
        return;
    }

    if (typeof RTCPeerConnection !== "function") {
        notifyError("connection", "Este navegador não oferece suporte a chamadas em tempo real.");
        return;
    }

    let pc;
    try {
        pc = new RTCPeerConnection(state.peerConnectionConfig);
    } catch (error) {
        notifyError("connection", "Não foi possível abrir a conexão de áudio com esta pessoa.");
        return;
    }

    // Both sides compute the same offerer role. Only the offerer pre-creates
    // transceivers; the answerer wires its tracks into the transceivers that
    // setRemoteDescription creates from the offer. This is important: browsers
    // do not reliably recycle manually pre-created transceivers on the
    // answering side, which would otherwise make the answer receive-only.
    const iAmInitiator = String(state.selfId) < String(peerId);

    const peer = {
        id: peerId,
        pc,
        micSender: null,
        videoSender: null,
        screenAudioSender: null,
        pendingCandidates: [],
        remote: {
            micStream: null,
            videoStream: null,
            screenAudioStream: null
        },
        failureNotified: false
    };

    if (iAmInitiator) {
        const currentVideoTrack = state.local.cameraOn
            ? state.local.cameraTrack
            : state.local.screenOn
                ? state.local.screenVideoTrack
                : state.local.placeholderVideoTrack;
        const currentScreenAudioTrack = state.local.screenOn && state.local.screenAudioTrack
            ? state.local.screenAudioTrack
            : state.local.placeholderScreenAudioTrack;

        const micTransceiver = addTransceiver(pc, "audio", state.local.micTransmitTrack, "mic");
        const videoTransceiver = addTransceiver(pc, "video", currentVideoTrack, "video");
        const screenAudioTransceiver = addTransceiver(
            pc,
            "audio",
            currentScreenAudioTrack,
            "screen-audio"
        );

        peer.micSender = micTransceiver?.sender || null;
        peer.videoSender = videoTransceiver?.sender || null;
        peer.screenAudioSender = screenAudioTransceiver?.sender || null;
        applyPreferredVideoCodec(videoTransceiver);
    }

    state.peers.set(peerId, peer);

    if (state.local.screenOn) {
        await applyVideoSenderParameters(
            peer,
            state.screenQuality.bitrateKbps,
            state.screenQuality.frameRate,
            state.screenQuality.contentMode === "motion" ? "maintain-framerate" : "maintain-resolution"
        );
    } else if (state.local.cameraOn) {
        await applyVideoSenderParameters(peer, 1500, 30, "balanced");
    }

    pc.addEventListener("track", (event) => handleRemoteTrack(peer, event));
    pc.addEventListener("icecandidate", (event) => {
        if (event.candidate && state.initialized) {
            void sendSignal(peerId, {
                type: "ice",
                candidate: event.candidate.toJSON()
            });
        }
    });
    pc.addEventListener("connectionstatechange", () => {
        if (pc.connectionState === "failed" && !peer.failureNotified) {
            peer.failureNotified = true;
            notifyError(
                "connection",
                "A conexão de áudio com uma pessoa falhou. Recarregue a página se ela não se recuperar."
            );
        }
    });

    await flushPeerSignals(peerId);

    if (iAmInitiator && pc.signalingState === "stable" && !pc.remoteDescription) {
        await createAndSendOffer(peer);
    }
}

function addTransceiver(pc, kind, track, slot) {
    try {
        if (track) {
            const stream = new MediaStream([track]);
            const transceiver = pc.addTransceiver(track, {
                direction: "sendrecv",
                streams: [stream]
            });
            transceiver.__ondaSlot = slot;
            return transceiver;
        }

        const transceiver = pc.addTransceiver(kind, { direction: "sendrecv" });
        transceiver.__ondaSlot = slot;
        return transceiver;
    } catch (error) {
        console.warn(`Onda: could not add ${slot} transceiver`, error);
        return null;
    }
}

async function createAndSendOffer(peer) {
    try {
        if (peer.pc.signalingState !== "stable") {
            return;
        }

        const offer = await peer.pc.createOffer();
        await peer.pc.setLocalDescription(offer);
        await sendSignal(peer.id, {
            type: "offer",
            sdp: peer.pc.localDescription?.sdp || offer.sdp
        });
    } catch (error) {
        console.warn("Onda: offer creation failed", error);
        notifyError("connection", "Não foi possível iniciar a transmissão com uma pessoa da sala.");
    }
}

export async function receiveSignal(peerId, rawPayload) {
    if (!state.initialized || !peerId || peerId === state.selfId) {
        return;
    }

    let payload;
    try {
        payload = JSON.parse(rawPayload);
    } catch {
        return;
    }

    const peer = state.peers.get(peerId);
    if (!peer) {
        bufferSignal(peerId, payload);
        return;
    }

    await handlePeerSignal(peer, payload);
}

function bufferSignal(peerId, payload) {
    const list = state.pendingSignals.get(peerId) || [];
    if (list.length >= 96) {
        list.shift();
    }

    list.push(payload);
    state.pendingSignals.set(peerId, list);
}

async function flushPeerSignals(peerId) {
    const peer = state.peers.get(peerId);
    const list = state.pendingSignals.get(peerId);
    if (!peer || !list || list.length === 0) {
        return;
    }

    state.pendingSignals.delete(peerId);
    for (const payload of list) {
        await handlePeerSignal(peer, payload);
    }
}

async function handlePeerSignal(peer, payload) {
    if (!payload || !peer || peer.pc.signalingState === "closed") {
        return;
    }

    const pc = peer.pc;

    try {
        if (payload.type === "offer") {
            if (!payload.sdp) {
                return;
            }

            await pc.setRemoteDescription({ type: "offer", sdp: payload.sdp });
            await configureAnswererTransceivers(peer);
            await flushRemoteCandidates(peer);

            const answer = await pc.createAnswer();
            await pc.setLocalDescription(answer);
            await sendSignal(peer.id, {
                type: "answer",
                sdp: pc.localDescription?.sdp || answer.sdp
            });
            return;
        }

        if (payload.type === "answer") {
            if (!payload.sdp || pc.signalingState !== "have-state.local-offer") {
                return;
            }

            await pc.setRemoteDescription({ type: "answer", sdp: payload.sdp });
            await flushRemoteCandidates(peer);
            return;
        }

        if (payload.type === "ice" && payload.candidate) {
            if (!pc.remoteDescription) {
                peer.pendingCandidates.push(payload.candidate);
                return;
            }

            try {
                await pc.addIceCandidate(payload.candidate);
            } catch (error) {
                console.warn("Onda: could not add ICE candidate", error);
            }
        }
    } catch (error) {
        console.warn("Onda: signalling error", error);
    }
}

async function flushRemoteCandidates(peer) {
    if (!peer.pc.remoteDescription || peer.pendingCandidates.length === 0) {
        return;
    }

    const candidates = peer.pendingCandidates.splice(0, peer.pendingCandidates.length);
    for (const candidate of candidates) {
        try {
            await peer.pc.addIceCandidate(candidate);
        } catch (error) {
            console.warn("Onda: could not flush ICE candidate", error);
        }
    }
}

/**
 * The answering side does not pre-create transceivers: Chrome creates fresh
 * recvonly transceivers from the offer. We label those, attach our outgoing
 * tracks and flip them to sendrecv before generating the answer. setStreams()
 * ensures the answer carries an msid so the offerer can surface the tracks.
 */
async function configureAnswererTransceivers(peer) {
    if (!peer.pc.remoteDescription || peer.micSender) {
        return;
    }

    const transceivers = peer.pc.getTransceivers().filter((transceiver) => !transceiver.stopped);
    const bySlot = new Map();
    let audioIndex = 0;

    for (const transceiver of transceivers) {
        const kind = transceiver.receiver?.track?.kind || transceiver.sender?.track?.kind;
        let slot = null;

        if (kind === "video") {
            slot = "video";
        } else if (kind === "audio") {
            slot = audioIndex === 0 ? "mic" : "screen-audio";
            audioIndex += 1;
        }

        if (slot) {
            transceiver.__ondaSlot = slot;
            bySlot.set(slot, transceiver);
        }
    }

    const localVideoTrack = state.local.cameraOn
        ? state.local.cameraTrack
        : state.local.screenOn
            ? state.local.screenVideoTrack
            : state.local.placeholderVideoTrack;

    const localScreenAudioTrack = state.local.screenOn && state.local.screenAudioTrack
        ? state.local.screenAudioTrack
        : state.local.placeholderScreenAudioTrack;

    await attachAnswererTrack(bySlot.get("mic"), state.local.micTransmitTrack);
    await attachAnswererTrack(bySlot.get("video"), localVideoTrack);
    await attachAnswererTrack(bySlot.get("screen-audio"), localScreenAudioTrack);

    peer.micSender = bySlot.get("mic")?.sender || null;
    peer.videoSender = bySlot.get("video")?.sender || null;
    peer.screenAudioSender = bySlot.get("screen-audio")?.sender || null;
    applyPreferredVideoCodec(bySlot.get("video"));

    if (state.local.screenOn) {
        await applyVideoSenderParameters(
            peer,
            state.screenQuality.bitrateKbps,
            state.screenQuality.frameRate,
            state.screenQuality.contentMode === "motion" ? "maintain-framerate" : "maintain-resolution"
        );
    } else if (state.local.cameraOn) {
        await applyVideoSenderParameters(peer, 1500, 30, "balanced");
    }
}

async function attachAnswererTrack(transceiver, track) {
    if (!transceiver || !track) {
        return;
    }

    try {
        await transceiver.sender.replaceTrack(track);
        transceiver.direction = "sendrecv";

        // setStreams is what keeps the outgoing track addressable by msid in
        // the SDP answer. It is supported by all browsers that support WebRTC
        // with transceivers.
        if (typeof transceiver.sender.setStreams === "function") {
            transceiver.sender.setStreams(new MediaStream([track]));
        }
    } catch (error) {
        console.warn("Onda: could not attach answerer media", error);
    }
}

async function sendSignal(peerId, payload) {
    if (!state.dotnetRef || !state.initialized) {
        return;
    }

    try {
        await state.dotnetRef.invokeMethodAsync("OnWebRtcSignal", peerId, JSON.stringify(payload));
    } catch {
        // The circuit or the target may already be gone.
    }
}

function handleRemoteTrack(peer, event) {
    const transceiver = event.transceiver;
    let slot = transceiver?.__ondaSlot || null;
    const track = event.track;
    if (!track) {
        return;
    }

    if (!slot) {
        // This can happen on the answering side before we have labelled the
        // auto-created transceivers. Audio m-lines are ordered mic then screen
        // audio, so their arrival order is deterministic.
        if (track.kind === "video") {
            slot = "video";
        } else if (track.kind === "audio") {
            slot = peer.remote.micStream ? "screen-audio" : "mic";
        }
    }

    if (slot === "mic") {
        peer.remote.micStream = new MediaStream([track]);
        setRemoteAudio(peer.id, "voice", track);
        return;
    }

    if (slot === "screen-audio") {
        peer.remote.screenAudioStream = new MediaStream([track]);
        setRemoteAudio(peer.id, "screen", track);
        return;
    }

    if (slot === "video" || !peer.remote.videoStream) {
        peer.remote.videoStream = new MediaStream([track]);
        syncMediaElements();
    }
}

export function closePeer(peerId) {
    const peer = state.peers.get(peerId);
    if (!peer) {
        return;
    }

    state.peers.delete(peerId);
    state.pendingSignals.delete(peerId);

    try {
        peer.pc.onicecandidate = null;
        peer.pc.ontrack = null;
        peer.pc.close();
    } catch {
        // Already closed.
    }

    removeRemoteAudio(`${peerId}:voice`);
    removeRemoteAudio(`${peerId}:screen`);

    document.querySelectorAll(`video[data-peer-id="${cssEscape(peerId)}"]`).forEach((video) => {
        video.srcObject = null;
        video.classList.remove("has-stream");
    });
}

export function disconnectPeer(peerId) {
    closePeer(peerId);
}

/* ------------------------------------------------------------------ */
/* Remote audio                                                       */
/* ------------------------------------------------------------------ */

function setRemoteAudio(peerId, channel, track) {
    if (!track) {
        return;
    }

    const key = `${peerId}:${channel}`;
    let item = state.remoteAudio.get(key);

    if (!item) {
        const element = document.createElement("audio");
        element.autoplay = true;
        element.playsInline = true;
        element.preload = "auto";
        element.className = REMOTE_AUDIO_ELEMENT_CLASS;
        element.setAttribute("aria-hidden", "true");
        element.style.display = "none";
        document.body.appendChild(element);
        item = { element, channel };
        state.remoteAudio.set(key, item);
    }

    try {
        item.element.srcObject = new MediaStream([track]);
        item.element.volume = getVolumePreference(peerId, channel);
        tryPlayRemoteAudio(item.element);
    } catch (error) {
        console.warn("Onda: could not attach remote audio", error);
    }
}

function getVolumePreference(peerId, channel) {
    const prefs = state.volumePrefs.get(peerId) || {
        voice: DEFAULT_VOLUME,
        screen: DEFAULT_VOLUME
    };
    const value = Number(prefs[channel]);
    return Number.isFinite(value) ? Math.min(1, Math.max(0, value)) : DEFAULT_VOLUME;
}

export function setPeerVolume(peerId, channel, value) {
    if (!peerId) {
        return;
    }

    const numericValue = Math.min(1, Math.max(0, Number(value)));
    if (!Number.isFinite(numericValue)) {
        return;
    }

    const normalizedChannel = channel === "screen" ? "screen" : "voice";
    const prefs = state.volumePrefs.get(peerId) || {
        voice: DEFAULT_VOLUME,
        screen: DEFAULT_VOLUME
    };
    prefs[normalizedChannel] = numericValue;
    state.volumePrefs.set(peerId, prefs);

    const item = state.remoteAudio.get(`${peerId}:${normalizedChannel}`);
    if (item) {
        item.element.volume = numericValue;
    }
}

function tryPlayRemoteAudio(element) {
    const promise = element.play();
    if (!promise || typeof promise.catch !== "function") {
        return;
    }

    promise.catch((error) => {
        if (error?.name === "NotAllowedError") {
            state.local.audioBlocked = true;
            notify("OnAudioPlaybackBlocked", true);
        }
    });
}

export async function playAllRemoteAudio() {
    if (state.remoteAudio.size === 0) {
        return;
    }

    let blocked = false;
    for (const item of state.remoteAudio.values()) {
        try {
            await item.element.play();
        } catch (error) {
            if (error?.name === "NotAllowedError") {
                blocked = true;
            }
        }
    }

    state.local.audioBlocked = blocked;
    notify("OnAudioPlaybackBlocked", blocked);
}

export async function resumeAudioPlayback() {
    resumeAudioContexts();
    await playAllRemoteAudio();
}

export function removeRemoteAudio(key) {
    const item = state.remoteAudio.get(key);
    if (!item) {
        return;
    }

    try {
        item.element.pause();
        item.element.srcObject = null;
    } catch {
        // Element is already detached.
    }

    item.element.remove();
    state.remoteAudio.delete(key);

    if (state.remoteAudio.size === 0 && state.local.audioBlocked) {
        state.local.audioBlocked = false;
        notify("OnAudioPlaybackBlocked", false);
    }
}

/* ------------------------------------------------------------------ */
/* Video elements and DOM                                             */
/* ------------------------------------------------------------------ */

export function syncMediaElements() {
    if (!state.initialized) {
        return;
    }

    const shouldProcess = typeof window.OndaModules?.shouldProcessStageVideo === "function"
        ? window.OndaModules.shouldProcessStageVideo
        : () => true;

    const videos = document.querySelectorAll("video[data-peer-id]");
    for (const video of videos) {
        const peerId = video.dataset.peerId;
        if (!peerId) {
            continue;
        }

        const allowed = shouldProcess(peerId, video);
        let stream = null;
        if (allowed) {
            if (peerId === state.selfId) {
                stream = state.local.presentationStream;
            } else {
                stream = state.peers.get(peerId)?.remote.videoStream || null;
            }
        }

        if (video.srcObject !== stream) {
            try {
                video.srcObject = stream;
                if (stream) {
                    video.play()
                        .then(() => video.classList.add("has-stream"))
                        .catch(() => {
                            // The media element is muted, so this is rare.
                        });
                } else {
                    video.classList.remove("has-stream");
                }
            } catch {
                // Element may be in the middle of being replaced.
            }
        }
    }
}


export function getDiagnostics() {
    return {
        initialized: state.initialized,
        roomId: state.roomId,
        selfId: state.selfId,
        provider: "mesh",
        quality: { ...state.screenQuality },
        local: {
            hasMic: state.local.hasMic,
            micOn: state.local.micOn,
            cameraOn: state.local.cameraOn,
            screenOn: state.local.screenOn,
            screenWithAudio: state.local.screenWithAudio,
            screenAudioEnabled: state.local.screenAudioTrack?.enabled ?? null,
            screenTrackId: state.local.screenVideoTrack?.id || null,
            hasPresentation: Boolean(state.local.presentationStream),
            screenSettings: state.local.screenVideoTrack?.getSettings?.() || null
        },
        peers: Array.from(state.peers.values()).map((peer) => {
            let senderEncodings = null;
            try {
                senderEncodings = peer.videoSender?.getParameters?.()?.encodings?.map((encoding) => ({
                    maxBitrate: encoding.maxBitrate || null,
                    maxFramerate: encoding.maxFramerate || null,
                    scaleResolutionDownBy: encoding.scaleResolutionDownBy || null
                })) || null;
            } catch {
                senderEncodings = null;
            }

            return {
                id: peer.id,
                connectionState: peer.pc.connectionState,
                iceConnectionState: peer.pc.iceConnectionState,
                signalingState: peer.pc.signalingState,
                hasRemoteVideo: Boolean(peer.remote.videoStream),
                hasRemoteMic: Boolean(peer.remote.micStream),
                senderEncodings,
                senders: {
                    mic: peer.micSender?.track?.kind || null,
                    video: peer.videoSender?.track?.kind || null,
                    screenAudio: peer.screenAudioSender?.track?.kind || null
                },
                transceivers: peer.pc.getTransceivers().map((transceiver, index) => ({
                    index,
                    slot: transceiver.__ondaSlot || null,
                    mid: transceiver.mid,
                    direction: transceiver.direction,
                    currentDirection: transceiver.currentDirection,
                    stopped: transceiver.stopped,
                    senderTrack: transceiver.sender?.track
                        ? {
                            kind: transceiver.sender.track.kind,
                            enabled: transceiver.sender.track.enabled,
                            readyState: transceiver.sender.track.readyState
                        }
                        : null,
                    receiverTrack: transceiver.receiver?.track
                        ? {
                            kind: transceiver.receiver.track.kind,
                            muted: transceiver.receiver.track.muted,
                            readyState: transceiver.receiver.track.readyState
                        }
                        : null
                })),
                localDescription: peer.pc.localDescription
                    ? { type: peer.pc.localDescription.type, sdp: peer.pc.localDescription.sdp }
                    : null,
                remoteDescription: peer.pc.remoteDescription
                    ? { type: peer.pc.remoteDescription.type, sdp: peer.pc.remoteDescription.sdp }
                    : null
            };
        }),
        remoteAudioSinks: Array.from(state.remoteAudio.entries()).map(([key, item]) => ({
            key,
            volume: item.element.volume,
            paused: item.element.paused,
            hasStream: Boolean(item.element.srcObject)
        }))
    };
}

/* ------------------------------------------------------------------ */
/* Notifications                                                      */
/* ------------------------------------------------------------------ */

