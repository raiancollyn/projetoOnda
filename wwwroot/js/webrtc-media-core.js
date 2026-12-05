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
import { syncMediaElements } from "./webrtc-peers.js";
export function createPlaceholderMedia() {
    try {
        state.local.placeholderMicTrack = createSilentAudioTrack("mic_placeholder");
        state.local.placeholderScreenAudioTrack = createSilentAudioTrack("screen_placeholder");
        state.local.micTransmitTrack = state.local.placeholderMicTrack;
    } catch (error) {
        console.warn("Onda: silent microphone tracks unavailable", error);
    }

    try {
        state.local.placeholderVideoTrack = createPlaceholderVideoTrack();
    } catch (error) {
        console.warn("Onda: placeholder video track unavailable", error);
    }
}

function createSilentAudioTrack(name) {
    const context = getAudioContext();
    const destination = context.createMediaStreamDestination();
    const gain = context.createGain();
    const oscillator = context.createOscillator();

    gain.gain.value = 0;
    oscillator.frequency.value = 220;
    oscillator.type = "sine";
    oscillator.connect(gain);
    gain.connect(destination);
    oscillator.start();

    const track = destination.stream.getAudioTracks()[0];
    if (track) {
        track.contentHint = "speech";
    }

    state.local.silentNodes.push(oscillator);

    return track || null;
}

function createPlaceholderVideoTrack() {
    const canvas = document.createElement("canvas");
    canvas.width = 16;
    canvas.height = 16;
    const context = canvas.getContext("2d");
    if (context) {
        context.fillStyle = "#07110e";
        context.fillRect(0, 0, canvas.width, canvas.height);
    }

    if (typeof canvas.captureStream !== "function") {
        return null;
    }

    const stream = canvas.captureStream(1);
    const track = stream.getVideoTracks()[0] || null;
    if (track) {
        track.contentHint = "motion";
    }

    state.local.placeholderCanvas = canvas;
    return track;
}



export function handleCameraEnded() {
    if (state.initialized && state.local.cameraOn) {
        stopCameraSession(true);
    }
}

export function stopCameraSession(notifyServer) {
    if (!state.local.cameraOn && !state.local.cameraStream) {
        return;
    }

    if (state.local.cameraTrack) {
        state.local.cameraTrack.removeEventListener("ended", handleCameraEnded);
        stopTrack(state.local.cameraTrack);
    }

    state.local.cameraStream = null;
    state.local.cameraTrack = null;
    state.local.cameraOn = false;

    if (state.local.presentationKind === "camera") {
        state.local.presentationStream = null;
        state.local.presentationKind = null;
    }

    replaceAllVideoTracks(state.local.placeholderVideoTrack);

    if (notifyServer) {
        notifyMediaState();
        syncMediaElements();
    }
}


export function handleScreenEnded() {
    if (state.initialized && state.local.screenOn) {
        stopScreenSession(true);
    }
}


export function handleScreenAudioEnded() {
    if (!state.initialized || !state.local.screenOn) {
        return;
    }

    state.local.screenAudioTrack = null;
    state.local.screenWithAudio = false;
    replaceAllScreenAudioTracks(state.local.placeholderScreenAudioTrack);
    notifyMediaState();
}

export function stopScreenSession(notifyServer) {
    if (!state.local.screenOn && !state.local.screenStream) {
        return;
    }

    if (state.local.screenVideoTrack) {
        state.local.screenVideoTrack.removeEventListener("ended", handleScreenEnded);
        stopTrack(state.local.screenVideoTrack);
    }

    if (state.local.screenAudioTrack) {
        state.local.screenAudioTrack.removeEventListener("ended", handleScreenAudioEnded);
        stopTrack(state.local.screenAudioTrack);
    }

    if (state.local.screenStream) {
        state.local.screenStream.getTracks().forEach(stopTrack);
    }

    state.local.screenStream = null;
    state.local.screenVideoTrack = null;
    state.local.screenAudioTrack = null;
    state.local.screenOn = false;
    state.local.screenWithAudio = false;

    if (state.local.presentationKind === "screen") {
        state.local.presentationStream = null;
        state.local.presentationKind = null;
    }

    replaceAllVideoTracks(state.local.placeholderVideoTrack);
    replaceAllScreenAudioTracks(state.local.placeholderScreenAudioTrack);

    if (notifyServer) {
        notifyMediaState();
        syncMediaElements();
    }
}

export function replaceAllVideoTracks(track) {
    for (const peer of state.peers.values()) {
        replaceSenderTrack(peer.videoSender, track);
    }
}

export function replaceAllScreenAudioTracks(track) {
    for (const peer of state.peers.values()) {
        replaceSenderTrack(peer.screenAudioSender, track);
    }
}

export async function replaceSenderTrack(sender, track) {
    if (!sender) {
        return;
    }

    try {
        await sender.replaceTrack(track || null);
    } catch (error) {
        console.warn("Onda: could not replace outgoing track", error);
    }
}

/* ------------------------------------------------------------------ */
/* Screen-share quality                                               */
/* ------------------------------------------------------------------ */

