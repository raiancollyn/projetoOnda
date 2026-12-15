import {
    state,
    DEFAULT_SCREEN_QUALITY,
    DEFAULT_CAMERA_QUALITY,
    ICE_CONFIG
} from "./webrtc-shared.js";
import { getCachedPreferredHardwareCodec } from "./codec-support.js";
export function normalizeScreenQuality(value) {
    const input = value && typeof value === "object" ? value : {};
    const height = Number(input.height);
    const frameRate = Number(input.frameRate);
    const bitrateKbps = Number(input.bitrateKbps);
    const width = Number(input.width);
    const codec = String(input.codec || "auto").toLowerCase();
    const contentMode = String(input.contentMode || "motion").toLowerCase();

    const normalizedHeight = [720, 1080, 1440, 2160].includes(height) ? height : 1080;
    return {
        preset: typeof input.preset === "string" ? input.preset : "custom",
        height: normalizedHeight,
        width: width > 0 ? Math.round(width) : Math.round(normalizedHeight * 16 / 9 / 2) * 2,
        frameRate: frameRate >= 10 && frameRate <= 60 ? Math.round(frameRate) : 30,
        bitrateKbps: Math.min(20000, Math.max(800, Number.isFinite(bitrateKbps) ? bitrateKbps : 5000)),
        codec: ["vp8", "vp9", "h264", "av1"].includes(codec) ? codec : "auto",
        contentMode: contentMode === "detail" ? "detail" : "motion"
    };
}

export function normalizeCameraQuality(value) {
    const input = value && typeof value === "object" ? value : {};
    const height = Number(input.height);
    const frameRate = Number(input.frameRate);
    const bitrateKbps = Number(input.bitrateKbps);
    const width = Number(input.width);
    const normalizedHeight = [480, 720, 1080, 1440, 2160].includes(height) ? height : 720;

    return {
        height: normalizedHeight,
        width: width > 0 ? Math.round(width) : Math.round(normalizedHeight * 16 / 9 / 2) * 2,
        frameRate: frameRate >= 10 && frameRate <= 60 ? Math.round(frameRate) : 30,
        bitrateKbps: Math.min(12000, Math.max(300, Number.isFinite(bitrateKbps) ? bitrateKbps : 1500))
    };
}

export function buildPeerConnectionConfig(iceServers) {
    const servers = Array.isArray(iceServers)
        ? iceServers
            .filter((server) => server && Array.isArray(server.urls) && server.urls.length > 0)
            .map((server) => {
                const entry = { urls: server.urls };
                if (server.username) {
                    entry.username = server.username;
                }
                if (server.credential) {
                    entry.credential = server.credential;
                }
                return entry;
            })
        : [];

    return {
        ...ICE_CONFIG,
        iceServers: servers.length > 0 ? servers : ICE_CONFIG.iceServers
    };
}

export function applyPreferredVideoCodec(transceiver) {
    if (!transceiver?.setCodecPreferences || !state.screenQuality.codec) {
        return;
    }

    let preferredCodec = state.screenQuality.codec;
    if (preferredCodec === "auto") {
        // No modo auto, usa H.264 em hardware quando a detecção já confirmou
        // suporte; sem confirmação, mantém a escolha padrão do navegador.
        preferredCodec = getCachedPreferredHardwareCodec();
        if (!preferredCodec) {
            return;
        }
    }

    if (typeof RTCRtpSender === "undefined" || typeof RTCRtpSender.getCapabilities !== "function") {
        return;
    }

    const capabilities = RTCRtpSender.getCapabilities("video");
    if (!capabilities?.codecs?.length) {
        return;
    }

    const mimeTypes = {
        vp8: "video/vp8",
        vp9: "video/vp9",
        h264: "video/h264",
        av1: "video/av1"
    };
    const targetMime = mimeTypes[preferredCodec];
    if (!targetMime) {
        return;
    }

    const preferred = capabilities.codecs.filter(
        (codec) => codec.mimeType?.toLowerCase() === targetMime
    );
    if (preferred.length === 0) {
        return;
    }

    const rest = capabilities.codecs.filter((codec) => !preferred.includes(codec));
    try {
        transceiver.setCodecPreferences([...preferred, ...rest]);
    } catch (error) {
        console.warn("Onda: could not apply codec preference", error);
    }
}

export async function applyVideoSenderParameters(peer, maxBitrateKbps, maxFramerate, degradationPreference) {
    const sender = peer.videoSender;
    if (!sender || peer.pc.signalingState === "closed") {
        return;
    }

    try {
        const parameters = sender.getParameters();
        if (!parameters.encodings || parameters.encodings.length === 0) {
            parameters.encodings = [{}];
        }

        for (const encoding of parameters.encodings) {
            encoding.maxBitrate = Math.round(maxBitrateKbps * 1000);
            encoding.maxFramerate = maxFramerate;
            encoding.scaleResolutionDownBy = 1;
        }

        if ("degradationPreference" in parameters) {
            parameters.degradationPreference = degradationPreference;
        }

        await sender.setParameters(parameters);
    } catch (error) {
        console.warn("Onda: could not apply outgoing video parameters", error);
    }
}

export async function applyScreenQualityToPeers() {
    for (const peer of state.peers.values()) {
        await applyVideoSenderParameters(
            peer,
            state.screenQuality.bitrateKbps,
            state.screenQuality.frameRate,
            state.screenQuality.contentMode === "motion" ? "maintain-framerate" : "maintain-resolution"
        );
    }
}

export async function applyCameraQualityToPeers() {
    for (const peer of state.peers.values()) {
        await applyVideoSenderParameters(
            peer,
            state.cameraQuality.bitrateKbps,
            state.cameraQuality.frameRate,
            "balanced"
        );
    }
}

function cameraCapabilitiesFromTrack(track) {
    if (!track) {
        return null;
    }

    const settings = track.getSettings?.() || {};
    const capabilities = track.getCapabilities?.() || {};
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
    const track = state.local.screenVideoTrack;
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

    try {
        await state.local.cameraTrack.applyConstraints({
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

    await applyCameraQualityToPeers();
    return true;
}

/**
 * Resume a qualidade da pior conexão P2P para o servidor. Usa RTT e perda de
 * pacotes das estatísticas do WebRTC, que existem em todos os navegadores.
 */
export async function measureConnectionQuality() {
    if (!state.peers || state.peers.size === 0) {
        return "unknown";
    }

    let worst = "excellent";
    let measured = false;
    for (const peer of state.peers.values()) {
        const pc = peer?.pc;
        if (!pc || pc.connectionState !== "connected") {
            continue;
        }

        try {
            const stats = await pc.getStats();
            let rtt = 0;
            let lost = 0;
            let received = 0;
            stats.forEach((entry) => {
                if (entry.type === "candidate-pair" &&
                    entry.state === "succeeded" &&
                    Number.isFinite(entry.currentRoundTripTime)) {
                    rtt = Math.max(rtt, entry.currentRoundTripTime * 1000);
                }
                if (entry.type === "inbound-rtp") {
                    received += Number(entry.packetsReceived) || 0;
                    lost += Number(entry.packetsLost) || 0;
                }
            });

            if (received === 0 && rtt === 0) {
                continue;
            }

            measured = true;
            const lossPercent = received > 0 ? (lost / (lost + received)) * 100 : 0;
            let quality = "good";
            if (rtt > 0 && rtt < 120 && lossPercent < 5) {
                quality = "excellent";
            } else if (rtt > 300 || lossPercent > 20) {
                quality = "poor";
            }

            const rank = { excellent: 3, good: 2, poor: 1, unknown: 0 };
            if (rank[quality] < rank[worst]) {
                worst = quality;
            }
        } catch {
            // A conexão pode ter fechado durante a leitura.
        }
    }

    return measured ? worst : "unknown";
}

export async function setScreenQuality(nextQuality) {
    state.screenQuality = normalizeScreenQuality(nextQuality);

    if (!state.initialized || !state.local.screenOn || !state.local.screenVideoTrack) {
        return false;
    }

    try {
        await state.local.screenVideoTrack.applyConstraints({
            frameRate: {
                ideal: state.screenQuality.frameRate,
                max: state.screenQuality.frameRate
            },
            width: { ideal: state.screenQuality.width },
            height: { ideal: state.screenQuality.height }
        });
    } catch (error) {
        console.warn("Onda: screen capture constraints could not be updated live", error);
    }

    state.local.screenVideoTrack.contentHint = state.screenQuality.contentMode === "motion" ? "motion" : "detail";
    await applyScreenQualityToPeers();
    return true;
}

/* ------------------------------------------------------------------ */
/* Peer connections                                                   */
/* ------------------------------------------------------------------ */

