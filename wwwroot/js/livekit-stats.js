import { Track } from "./vendor/livekit-client.esm.mjs";
import { state } from "./livekit-shared.js";

let previousSample = null;

function limitationRank(reason) {
    switch (String(reason || "").toLowerCase()) {
        case "cpu":
            return 3;
        case "bandwidth":
            return 2;
        case "other":
            return 1;
        default:
            return 0;
    }
}

function worseLimitation(current, next) {
    return limitationRank(next) > limitationRank(current)
        ? String(next).toLowerCase()
        : current;
}

function shortCodec(value) {
    const text = String(value || "").toLowerCase();
    if (text.includes("h264") || text.includes("avc")) return "H.264";
    if (text.includes("av1")) return "AV1";
    if (text.includes("vp9")) return "VP9";
    if (text.includes("vp8")) return "VP8";
    return text ? text.toUpperCase() : null;
}

export async function getScreenShareStats() {
    const localTrack = state.local.screenVideoTrack;
    if (!state.initialized ||
        !state.local.screenOn ||
        !localTrack ||
        typeof localTrack.getSenderStats !== "function") {
        previousSample = null;
        return null;
    }

    let items;
    try {
        items = await localTrack.getSenderStats();
    } catch {
        return null;
    }

    if (!Array.isArray(items) || items.length === 0) {
        return null;
    }

    const now = performance.now();
    let bytesSent = 0;
    let framesSent = 0;
    let fps = 0;
    let width = 0;
    let height = 0;
    let limitation = "none";
    let rttMs = null;
    let packetsSent = 0;
    let packetsLost = 0;

    for (const item of items) {
        bytesSent += Number(item.bytesSent) || 0;
        framesSent += Number(item.framesSent) || 0;
        fps = Math.max(fps, Number(item.framesPerSecond) || 0);
        width = Math.max(width, Number(item.frameWidth) || 0);
        height = Math.max(height, Number(item.frameHeight) || 0);
        limitation = worseLimitation(limitation, item.qualityLimitationReason || "none");
        packetsSent += Number(item.packetsSent) || 0;
        packetsLost += Number(item.packetsLost) || 0;
        if (rttMs === null && Number.isFinite(Number(item.roundTripTime))) {
            rttMs = Number(item.roundTripTime) * 1000;
        }
    }

    let kbps = 0;
    if (previousSample) {
        const elapsed = (now - previousSample.at) / 1000;
        if (elapsed > 0.2) {
            kbps = Math.max(0, ((bytesSent - previousSample.bytes) * 8) / 1000 / elapsed);
            if (!fps) {
                fps = Math.max(0, (framesSent - previousSample.frames) / elapsed);
            }
        }
    }

    previousSample = { at: now, bytes: bytesSent, frames: framesSent };

    let codec = null;
    try {
        const publication = state.room?.localParticipant
            ?.getTrackPublication(Track.Source.ScreenShare);
        codec = shortCodec(publication?.codec || publication?.track?.codec);
    } catch {
        codec = null;
    }

    const totalPackets = packetsSent + Math.max(0, packetsLost);
    const lossPercent = totalPackets > 0
        ? Math.min(100, (Math.max(0, packetsLost) / totalPackets) * 100)
        : null;

    return {
        fps: Math.round(fps * 10) / 10,
        kbps: Math.round(kbps),
        width,
        height,
        limitation,
        rttMs: rttMs === null ? null : Math.round(rttMs),
        lossPercent: lossPercent === null ? null : Math.round(lossPercent * 10) / 10,
        codec,
        layers: items.length
    };
}
