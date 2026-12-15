/*
 * Onda LiveKit / SFU — fachada pública.
 *
 * Implementação dividida por responsabilidade:
 *   livekit-shared.js       estado mutável, preferências, notificações e utilitários
 *   livekit-audio.js        microfone, RNNoise, volume e dispositivos de áudio
 *   livekit-camera.js       câmera e troca de dispositivo
 *   livekit-screen.js       compartilhamento de tela e áudio da tela
 *   livekit-peers.js        eventos da Room, tracks remotos, PiP, volume e sync
 *   livekit-quality.js      qualidade/capabilities de câmera e tela
 *   livekit-lifecycle.js    initialize/dispose, reconexão, heartbeat e página
 *   livekit-diagnostics.js  snapshot para testes e depuração
 *
 * Room.razor continua importando este arquivo e usando os mesmos nomes.
 */

export { initialize, disposeRoom, resumeAudioPlayback } from "./livekit-lifecycle.js";
export {
    setRnnoiseEnabled,
    toggleMicrophone,
    setAudioInputVolume,
    switchAudioInput,
    setAudioProcessing,
    setAudioOutputVolume,
    setAudioOutputDevice,
    getAudioSettings
} from "./livekit-audio.js";
export {
    toggleCamera,
    switchCamera,
    getCameraOptions,
    setCameraTorch
} from "./livekit-camera.js";
export {
    toggleScreenShare,
    switchScreenSource,
    setScreenAudioEnabled
} from "./livekit-screen.js";
export {
    setPipFocus,
    setPeerVolume,
    syncMediaElements
} from "./livekit-peers.js";
export {
    setScreenQuality,
    getCameraCapabilities,
    getScreenCapabilities,
    setCameraQuality
} from "./livekit-quality.js";
export { getDiagnostics } from "./livekit-diagnostics.js";
export { getScreenShareStats } from "./livekit-stats.js";
