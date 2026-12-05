/*
 * Mídia local do modo WebRTC mesh — fachada.
 *
 * Implementação:
 *   webrtc-media-core.js    placeholders, teardown de câmera/tela e troca de tracks
 *   webrtc-media-audio.js   microfone e monitor de fala
 *   webrtc-media-camera.js  câmera, troca de dispositivo e lanterna
 *   webrtc-media-screen.js  compartilhamento de tela e áudio da tela
 */

export { createPlaceholderMedia } from "./webrtc-media-core.js";
export {
    acquireMicrophone,
    toggleMicrophone,
    stopSpeakingMonitor
} from "./webrtc-media-audio.js";
export {
    toggleCamera,
    switchCamera,
    getCameraOptions,
    setCameraTorch
} from "./webrtc-media-camera.js";
export {
    toggleScreenShare,
    switchScreenSource,
    setScreenAudioEnabled
} from "./webrtc-media-screen.js";
