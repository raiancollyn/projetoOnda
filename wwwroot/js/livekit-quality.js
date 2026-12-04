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
    normalizeScreenQuality,
    normalizeCameraQuality,
    notifyMediaState
} from "./livekit-shared.js";
import { syncMediaElements } from "./livekit-peers.js";
export async function setScreenQuality(nextQuality) {
    state.quality = normalizeScreenQuality(nextQuality);

    if (!state.initialized || !state.room || !state.local.screenOn || !state.local.screenVideoTrack) {
        return false;
    }

    const mediaTrack = state.local.screenVideoTrack.mediaStreamTrack;
    try {
        await mediaTrack.applyConstraints({
            frameRate: {
                ideal: state.quality.frameRate,
                max: state.quality.frameRate
            },
            width: { ideal: state.quality.width },
            height: { ideal: state.quality.height }
        });
    } catch (error) {
        console.warn("Onda: screen capture constraints could not be updated live", error);
    }

    mediaTrack.contentHint = state.quality.contentMode === "motion" ? "motion" : "detail";

    // Encoding é atualizado no sender atual; não republicamos a faixa, então
    // os participantes remotos continuam inscritos sem interrupção.
    const sender = state.local.screenVideoTrack.sender;
    if (sender) {
        try {
            const parameters = sender.getParameters();
            const encodings = parameters.encodings || [];
            const targetBitrate = Math.round(state.quality.bitrateKbps * 1000);
            const currentPeak = Math.max(0, ...encodings.map((encoding) => encoding.maxBitrate || 0));

            if (encodings.length === 0) {
                parameters.encodings = [{
                    maxBitrate: targetBitrate,
                    maxFramerate: state.quality.frameRate
                }];
            } else {
                for (const encoding of encodings) {
                    if (currentPeak > 0 && encoding.maxBitrate) {
                        encoding.maxBitrate = Math.max(
                            150000,
                            Math.round(encoding.maxBitrate * (targetBitrate / currentPeak)));
                    } else {
                        encoding.maxBitrate = targetBitrate;
                    }
                    encoding.maxFramerate = state.quality.frameRate;
                }
            }

            if ("degradationPreference" in parameters) {
                parameters.degradationPreference = state.quality.contentMode === "motion"
                    ? "maintain-framerate"
                    : "maintain-resolution";
            }

            await sender.setParameters(parameters);
        } catch (error) {
            console.warn("Onda: live screen encoding update failed", error);
        }
    }

    notifyMediaState();
    syncMediaElements();
    return true;
}

function cameraCapabilitiesFromTrack(track) {
    const mediaTrack = track?.mediaStreamTrack;
    if (!mediaTrack) {
        return null;
    }

    const settings = mediaTrack.getSettings?.() || {};
    const capabilities = mediaTrack.getCapabilities?.() || {};
    const width = Number(settings.width) || 0;
    const height = Number(settings.height) || 0;
    const frameRate = Number(settings.frameRate) || 0;

    return {
        maxWidth: Number(capabilities.width?.max) || width || 1280,
        maxHeight: Number(capabilities.height?.max) || height || 720,
        maxFrameRate: Number(capabilities.frameRate?.max) || frameRate || 30,
        width,
        height,
        frameRate,
        estimated: false
    };
}

export function getCameraCapabilities() {
    return cameraCapabilitiesFromTrack(state.local.cameraTrack);
}

export function getScreenCapabilities() {
    const track = state.local.screenVideoTrack?.mediaStreamTrack;
    if (track) {
        const settings = track.getSettings?.() || {};
        const capabilities = track.getCapabilities?.() || {};
        return {
            maxWidth: Number(capabilities.width?.max) || Number(settings.width) || 0,
            maxHeight: Number(capabilities.height?.max) || Number(settings.height) || 0,
            maxFrameRate: Math.max(60, Number(capabilities.frameRate?.max) || 0),
            width: Number(settings.width) || 0,
            height: Number(settings.height) || 0,
            frameRate: Number(settings.frameRate) || 0,
            estimated: false
        };
    }

    const dpr = window.devicePixelRatio || 1;
    const width = Math.round((window.screen?.width || 1920) * dpr);
    const height = Math.round((window.screen?.height || 1080) * dpr);
    return {
        maxWidth: width,
        maxHeight: height,
        maxFrameRate: 60,
        width,
        height,
        frameRate: 60,
        estimated: true
    };
}

export async function setCameraQuality(nextQuality) {
    state.cameraQuality = normalizeCameraQuality(nextQuality);

    if (!state.initialized || !state.local.cameraOn || !state.local.cameraTrack) {
        return false;
    }

    const mediaTrack = state.local.cameraTrack.mediaStreamTrack;
    try {
        await mediaTrack.applyConstraints({
            width: { ideal: state.cameraQuality.width },
            height: { ideal: state.cameraQuality.height },
            frameRate: {
                ideal: state.cameraQuality.frameRate,
                max: state.cameraQuality.frameRate
            }
        });
    } catch (error) {
        console.warn("Onda: camera constraints could not be updated live", error);
    }

    const sender = state.local.cameraTrack.sender;
    if (sender) {
        try {
            const parameters = sender.getParameters();
            const encodings = parameters.encodings || [];
            const bitrate = Math.round(state.cameraQuality.bitrateKbps * 1000);
            if (encodings.length === 0) {
                parameters.encodings = [{
                    maxBitrate: bitrate,
                    maxFramerate: state.cameraQuality.frameRate
                }];
            } else {
                for (const encoding of encodings) {
                    encoding.maxBitrate = bitrate;
                    encoding.maxFramerate = state.cameraQuality.frameRate;
                }
            }
            await sender.setParameters(parameters);
        } catch (error) {
            console.warn("Onda: camera encoding update failed", error);
        }
    }

    notifyMediaState();
    syncMediaElements();
    return true;
}

/* ------------------------------------------------------------------ */
/* Diagnostics                                                        */
/* ------------------------------------------------------------------ */

