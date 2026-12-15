/*
 * Detecção best-effort de encoder de vídeo em hardware.
 *
 * O modo "auto" do Onda pergunta ao navegador se H.264 (o codec com suporte
 * mais amplo entre espectadores) consegue codificar de forma eficiente em
 * energia (powerEfficient), o que no Chromium/Electron indica o encoder de
 * hardware da GPU. Sem essa confirmação, o modo auto continua com o padrão do
 * navegador (VP8/VP9), que funciona em qualquer máquina.
 *
 * AV1 não entra no automático de propósito: mesmo com hardware no
 * transmissor, espectadores sem decodificador AV1 não conseguiriam assistir.
 */

let cachedCodec = null;
let detectionPromise = null;

const H264_CONTENT_TYPES = [
    "video/avc1.42001f",
    "video/avc1.4d401f",
    "video/avc1.640028"
];

const H264_CODEC_STRINGS = [
    "avc1.42001f",
    "avc1.4d401f",
    "avc1.640028"
];

async function probeWithMediaCapabilities() {
    const mediaCapabilities = navigator.mediaCapabilities;
    if (typeof mediaCapabilities?.encodingInfo !== "function") {
        return null;
    }

    for (const contentType of H264_CONTENT_TYPES) {
        try {
            const info = await mediaCapabilities.encodingInfo({
                type: "record",
                video: {
                    contentType,
                    width: 1280,
                    height: 720,
                    bitrate: 8_000_000,
                    framerate: 60
                }
            });
            if (info?.supported && info.powerEfficient) {
                return true;
            }
        } catch {
            // Perfil não suportado; tenta o próximo.
        }
    }

    return false;
}

async function probeWithVideoEncoder() {
    if (typeof VideoEncoder === "undefined" ||
        typeof VideoEncoder.isConfigSupported !== "function") {
        return false;
    }

    for (const codec of H264_CODEC_STRINGS) {
        try {
            const result = await VideoEncoder.isConfigSupported({
                codec,
                width: 1280,
                height: 720,
                bitrate: 8_000_000,
                framerate: 60,
                hardwareAcceleration: "prefer-hardware"
            });
            if (result?.supported) {
                return true;
            }
        } catch {
            // Codec não suportado.
        }
    }

    return false;
}

/**
 * Resolve o codec para o modo "auto": "h264" quando há indício de encoder de
 * hardware, ou null para manter a escolha automática do navegador.
 * O resultado fica em cache por carregamento da página.
 */
export async function detectPreferredHardwareCodec() {
    if (cachedCodec !== null) {
        return cachedCodec;
    }

    if (detectionPromise) {
        return detectionPromise;
    }

    detectionPromise = (async () => {
        let hardwareH264 = null;
        try {
            hardwareH264 = await probeWithMediaCapabilities();
        } catch {
            hardwareH264 = null;
        }

        if (hardwareH264 === null) {
            try {
                hardwareH264 = await probeWithVideoEncoder();
            } catch {
                hardwareH264 = false;
            }
        }

        cachedCodec = hardwareH264 ? "h264" : null;
        return cachedCodec;
    })().finally(() => {
        detectionPromise = null;
    });

    return detectionPromise;
}

/** Resultado já detectado, ou null se a detecção ainda não rodou/negou hardware. */
export function getCachedPreferredHardwareCodec() {
    return cachedCodec;
}
