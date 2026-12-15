/*
 * Onda WebRTC mesh — fachada pública.
 *
 * A implementação foi dividida por responsabilidade:
 *   webrtc-shared.js     estado mutável, áudio base, notificações e utilitários
 *   webrtc-quality.js    normalização e aplicação de qualidade/capabilities
 *   webrtc-media.js      microfone, câmera, tela e tracks locais
 *   webrtc-peers.js      peers, sinalização, áudio remoto, volume e PiP de mídia
 *   webrtc-lifecycle.js  initialize/dispose, heartbeat e ciclo da página
 *
 * Room.razor continua importando este arquivo e usando os mesmos nomes.
 */

export { initialize, disposeRoom } from "./webrtc-lifecycle.js";
export {
    toggleMicrophone,
    toggleCamera,
    switchCamera,
    getCameraOptions,
    setCameraTorch,
    toggleScreenShare,
    switchScreenSource,
    setScreenAudioEnabled
} from "./webrtc-media.js";
export {
    getCameraCapabilities,
    getScreenCapabilities,
    setCameraQuality,
    setScreenQuality
} from "./webrtc-quality.js";
export {
    connectPeer,
    receiveSignal,
    disconnectPeer,
    setPeerVolume,
    resumeAudioPlayback,
    syncMediaElements,
    getDiagnostics
} from "./webrtc-peers.js";
export { getScreenShareStats } from "./webrtc-stats.js";
