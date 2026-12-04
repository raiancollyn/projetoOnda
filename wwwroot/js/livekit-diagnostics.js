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
import { state } from "./livekit-shared.js";
import { stopSpeakingMonitor } from "./livekit-audio.js";
import { getVolume } from "./livekit-peers.js";
export function getDiagnostics() {
    const screenPublication = state.room?.localParticipant?.getTrackPublication(Track.Source.ScreenShare);
    const screenVideoSettings = state.local.screenVideoTrack?.mediaStreamTrack?.getSettings?.() || null;
    let screenEncodings = null;
    try {
        screenEncodings = state.local.screenVideoTrack?.sender
            ?.getParameters?.()
            ?.encodings?.map((encoding) => ({
                maxBitrate: encoding.maxBitrate || null,
                maxFramerate: encoding.maxFramerate || null,
                scaleResolutionDownBy: encoding.scaleResolutionDownBy || null,
                active: encoding.active
            })) || null;
    } catch {
        screenEncodings = null;
    }

    return {
        initialized: state.initialized,
        provider: "livekit",
        roomId: state.roomId,
        selfId: state.selfId,
        roomState: state.room?.state || "disconnected",
        quality: { ...state.quality },
        local: {
            hasMic: state.local.hasMic,
            micOn: state.local.micOn,
            cameraOn: state.local.cameraOn,
            screenOn: state.local.screenOn,
            screenWithAudio: state.local.screenWithAudio,
            screenAudioEnabled: state.local.screenAudioTrack?.mediaStreamTrack?.enabled ?? null,
            screenTrackId: state.local.screenVideoTrack?.mediaStreamTrack?.id || null,
            hasPresentation: Boolean(state.local.presentationTrack)
        },
        localScreen: screenVideoSettings
            ? {
                width: screenVideoSettings.width,
                height: screenVideoSettings.height,
                frameRate: screenVideoSettings.frameRate,
                codec: screenPublication?.codec || null
            }
            : null,
        screenPublication: Boolean(screenPublication),
        screenAudioPublication: Boolean(state.room?.localParticipant?.getTrackPublication(Track.Source.ScreenShareAudio)),
        screenEncodings,
        remoteParticipants: state.room ? Array.from(state.room.remoteParticipants.keys()) : [],
        remoteVideos: Array.from(state.remoteVideos.keys()),
        remoteAudioSinks: Array.from(state.remoteAudios.entries()).map(([key, item]) => ({
            key,
            volume: getVolume(key.split(":")[0], item.channel),
            elementVolume: item.element.volume,
            paused: item.element.paused,
            hasStream: Boolean(item.element.srcObject)
        }))
    };
}

/* ------------------------------------------------------------------ */
/* Notifications and cleanup                                          */
/* ------------------------------------------------------------------ */

