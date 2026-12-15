import { state } from "./webrtc-shared.js";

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

function shortCodecFromMime(value) {
    const text = String(value || "").toLowerCase();
    if (text.includes("h264") || text.includes("avc")) return "H.264";
    if (text.includes("av1")) return "AV1";
    if (text.includes("vp9")) return "VP9";
    if (text.includes("vp8")) return "VP8";
    return null;
}

export async function getScreenShareStats() {
    if (!state.initialized || !state.local.screenOn || !state.peers || state.peers.size === 0) {
        previousSample = null;
        return null;
    }

    const now = performance.now();
    let bytesSent = 0;
    let framesSent = 0;
    let minEntryFps = Number.POSITIVE_INFINITY;
    let width = 0;
    let height = 0;
    let limitation = "none";
    let rttMs = null;
    let lossPercent = null;
    let codec = null;
    let layers = 0;

    for (const peer of state.peers.values()) {
        const pc = peer?.pc;
        if (!pc) {
            continue;
        }

        // Inclui peers ainda conectando: enquanto o outbound-rtp não existe,
        // as métricas ficam zeradas e o palco mostra "Coletando estatísticas...".
        layers += 1;

        if (!codec) {
            try {
                const parameters = peer.videoSender?.getParameters?.();
                const mime = parameters?.codecs?.find((item) =>
                    item.mimeType && !item.mimeType.toLowerCase().includes("rtx"))?.mimeType
                    || parameters?.codecs?.[0]?.mimeType;
                codec = shortCodecFromMime(mime);
            } catch {
                codec = null;
            }
        }

        try {
            const stats = await pc.getStats();
            stats.forEach((entry) => {
                if (entry.type === "outbound-rtp" &&
                    (entry.kind === "video" || entry.mediaType === "video")) {
                    bytesSent += Number(entry.bytesSent) || 0;
                    framesSent += Number(entry.framesSent) || 0;
                    const entryFps = Number(entry.framesPerSecond);
                    if (Number.isFinite(entryFps) && entryFps > 0) {
                        minEntryFps = Math.min(minEntryFps, entryFps);
                    }
                    width = Math.max(width, Number(entry.frameWidth) || 0);
                    height = Math.max(height, Number(entry.frameHeight) || 0);
                    limitation = worseLimitation(
                        limitation,
                        entry.qualityLimitationReason || "none");
                } else if (entry.type === "candidate-pair" &&
                    entry.state === "succeeded" &&
                    Number.isFinite(Number(entry.currentRoundTripTime))) {
                    const rtt = Number(entry.currentRoundTripTime) * 1000;
                    rttMs = rttMs === null ? rtt : Math.max(rttMs, rtt);
                } else if (entry.type === "remote-inbound-rtp" &&
                    (entry.kind === "video" || entry.mediaType === "video")) {
                    if (Number.isFinite(Number(entry.fractionLost))) {
                        lossPercent = Math.max(
                            lossPercent ?? 0,
                            Math.max(0, Number(entry.fractionLost) * 100));
                    }
                    if (rttMs === null && Number.isFinite(Number(entry.roundTripTime))) {
                        rttMs = Number(entry.roundTripTime) * 1000;
                    }
                }
            });
        } catch {
            // A conexão pode ter fechado durante a leitura.
        }
    }

    if (layers === 0) {
        previousSample = null;
        return null;
    }

    let kbps = 0;
    let computedFps = Number.isFinite(minEntryFps) ? minEntryFps : 0;
    if (previousSample) {
        const elapsed = (now - previousSample.at) / 1000;
        if (elapsed > 0.2) {
            kbps = Math.max(0, ((bytesSent - previousSample.bytes) * 8) / 1000 / elapsed);
            if (!computedFps) {
                computedFps = Math.max(0, (framesSent - previousSample.frames) / elapsed);
            }
        }
    }

    previousSample = { at: now, bytes: bytesSent, frames: framesSent };

    return {
        fps: Math.round(computedFps * 10) / 10,
        kbps: Math.round(kbps),
        width,
        height,
        limitation,
        rttMs: rttMs === null ? null : Math.round(rttMs),
        lossPercent: lossPercent === null ? null : Math.round(lossPercent * 10) / 10,
        codec,
        layers
    };
}
