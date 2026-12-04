(function () {
    "use strict";
    const Onda = window.OndaModules = window.OndaModules || {};

    function nativeMediaPlugin() {
        return window.Capacitor?.Plugins?.OndaMedia || null;
    }

    function isNativeMobile() {
        const plugin = nativeMediaPlugin();
        if (!plugin) {
            return false;
        }

        try {
            return window.Capacitor?.isNativePlatform?.() !== false &&
                window.Capacitor?.getPlatform?.() === "android";
        } catch {
            return true;
        }
    }

    async function startNativeCall(url, token, roomId, guestId, presenceUrl, guestName, avatarTone, cameraQuality, presenceToken) {
        const plugin = nativeMediaPlugin();
        if (!plugin) {
            throw new Error("Ponte nativa de mídia indisponível.");
        }

        const result = await plugin.startCall({
            url,
            token,
            roomId,
            guestId,
            presenceUrl,
            guestName,
            avatarTone,
            cameraQuality,
            presenceToken
        });

        window.setTimeout(() => {
            void applyNativeAudioPreferences(plugin);
        }, 1500);

        return result;
    }

    async function stopNativeCall() {
        const plugin = nativeMediaPlugin();
        if (!plugin) {
            return;
        }

        return plugin.stopCallService();
    }

    async function setNativeMic(enabled) {
        const plugin = nativeMediaPlugin();
        if (!plugin) {
            throw new Error("Ponte nativa de mídia indisponível.");
        }

        return plugin.setMic({ enabled: Boolean(enabled) });
    }

    async function setNativeCamera(enabled) {
        const plugin = nativeMediaPlugin();
        if (!plugin) {
            throw new Error("Ponte nativa de mídia indisponível.");
        }

        const result = await plugin.setCamera({ enabled: Boolean(enabled) });
        return Boolean(result?.enabled);
    }

    async function getNativeCamera() {
        const plugin = nativeMediaPlugin();
        if (!plugin) {
            return false;
        }

        const result = await plugin.getCamera();
        return Boolean(result?.enabled);
    }

    async function startNativeScreenShare(quality) {
        const plugin = nativeMediaPlugin();
        if (!plugin) {
            return false;
        }

        const result = await plugin.startScreenShare({ quality });
        return Boolean(result?.requested);
    }

    async function stopNativeScreenShare() {
        const plugin = nativeMediaPlugin();
        if (!plugin) {
            return false;
        }

        const result = await plugin.stopScreenShare();
        return Boolean(result?.requested);
    }

    async function getNativeScreenShare() {
        const plugin = nativeMediaPlugin();
        if (!plugin) {
            return false;
        }

        const result = await plugin.getScreenShare();
        return Boolean(result?.enabled);
    }

    async function setNativeScreenQuality(width, height, frameRate, bitrateKbps) {
        const plugin = nativeMediaPlugin();
        if (!plugin) {
            return false;
        }

        const result = await plugin.setScreenQuality({
            width: Math.round(Number(width) || 1920),
            height: Math.round(Number(height) || 1080),
            frameRate: Math.round(Number(frameRate) || 30),
            bitrateKbps: Math.round(Number(bitrateKbps) || 4000)
        });
        return Boolean(result?.applied);
    }

    async function getNativeRnnoise() {
        const plugin = nativeMediaPlugin();
        if (!plugin) {
            return true;
        }

        const result = await plugin.getAudioProcessing();
        return result?.rnnoise !== false;
    }

    async function setNativeRnnoise(enabled) {
        const plugin = nativeMediaPlugin();
        if (!plugin) {
            return false;
        }

        const value = Boolean(enabled);
        const result = await plugin.setAudioProcessing({ rnnoise: value });
        return result?.rnnoise === value;
    }

    async function getNativeCameraOptions() {
        const plugin = nativeMediaPlugin();
        if (!plugin) {
            return null;
        }

        return plugin.getCameraOptions();
    }

    async function switchNativeCamera(deviceId) {
        const plugin = nativeMediaPlugin();
        if (!plugin) {
            return false;
        }

        const result = await plugin.switchCamera({ deviceId: deviceId || "" });
        return Boolean(result?.changed);
    }

    async function setNativeCameraTorch(enabled) {
        const plugin = nativeMediaPlugin();
        if (!plugin) {
            return false;
        }

        const result = await plugin.setCameraTorch({ enabled: Boolean(enabled) });
        return Boolean(result?.changed);
    }

    async function setNativeCameraQuality(width, height, frameRate, bitrateKbps) {
        const plugin = nativeMediaPlugin();
        if (!plugin) {
            return false;
        }

        const result = await plugin.setCameraQuality({
            width: Math.round(Number(width) || 1280),
            height: Math.round(Number(height) || 720),
            frameRate: Math.round(Number(frameRate) || 30),
            bitrateKbps: Math.round(Number(bitrateKbps) || 1500)
        });
        return Boolean(result?.applied);
    }

    let nativeMicDotNetRef = null;
    let nativeMicSyncInstalled = false;

    let exitGuardRef = null;
    let exitGuardActive = false;
    let exitGuardUrl = "";
    let exitGuardPrompting = false;

    function registerExitGuard(dotNetRef) {
        exitGuardRef = dotNetRef;
    }

    function handleBeforeUnload(event) {
        if (!exitGuardActive) {
            return;
        }

        event.preventDefault();
        event.returnValue = "";
        return "";
    }

    function handleExitPopState() {
        if (!exitGuardActive) {
            return;
        }

        try {
            history.pushState({ ondaRoom: true }, "", exitGuardUrl || location.href);
        } catch {
            // History may be unavailable in an embedded webview.
        }

        if (exitGuardPrompting || !exitGuardRef) {
            return;
        }

        exitGuardPrompting = true;
        const finish = () => {
            exitGuardPrompting = false;
        };

        try {
            Promise.resolve(exitGuardRef.invokeMethodAsync("OnExitRequested"))
                .then(finish, finish);
        } catch {
            finish();
        }
    }

    function setRoomExitGuard(enabled) {
        if (enabled) {
            if (exitGuardActive) {
                return;
            }

            exitGuardActive = true;
            exitGuardPrompting = false;
            exitGuardUrl = location.href;
            try {
                history.pushState({ ondaRoom: true }, "", exitGuardUrl);
            } catch {
                // The guard still works through beforeunload.
            }
            if (!isNativeMobile() && !window.ondaDesktop?.isDesktop) {
                window.addEventListener("beforeunload", handleBeforeUnload);
            }
            window.addEventListener("popstate", handleExitPopState);
            return;
        }

        exitGuardActive = false;
        exitGuardPrompting = false;
        window.removeEventListener("beforeunload", handleBeforeUnload);
        window.removeEventListener("popstate", handleExitPopState);
        try {
            history.replaceState(null, "", location.href);
        } catch {
            // Ignore history failures during teardown.
        }
    }

    async function syncNativeMicState() {
        const plugin = nativeMediaPlugin();
        if (!nativeMicDotNetRef || !plugin) {
            return;
        }

        try {
            const [mic, camera, screen] = await Promise.all([
                plugin.getMic(),
                plugin.getCamera(),
                plugin.getScreenShare()
            ]);
            await nativeMicDotNetRef.invokeMethodAsync("OnNativeMicChanged", Boolean(mic?.enabled));
            await nativeMicDotNetRef.invokeMethodAsync("OnNativeCameraChanged", Boolean(camera?.enabled));
            await nativeMicDotNetRef.invokeMethodAsync("OnNativeScreenChanged", Boolean(screen?.enabled));
        } catch {
            // The WebView may be gone or the call may have ended.
        }
    }

    function registerNativeMicListener(dotNetRef) {
        nativeMicDotNetRef = dotNetRef;
        if (!nativeMicSyncInstalled) {
            nativeMicSyncInstalled = true;
            document.addEventListener("visibilitychange", () => {
                if (!document.hidden) {
                    void syncNativeMicState();
                }
            });
            window.addEventListener("focus", () => void syncNativeMicState());
            window.setInterval(() => {
                if (!document.hidden) {
                    void syncNativeMicState();
                }
            }, 10_000);
        }

        window.setTimeout(() => void syncNativeMicState(), 300);
    }

    async function getNativeMic() {
        const plugin = nativeMediaPlugin();
        if (!plugin) {
            return false;
        }

        const result = await plugin.getMic();
        return Boolean(result?.enabled);
    }

    const nativeAudioPrefsKey = "onda.audio.native";

    function readNativeAudioPreferences() {
        try {
            const parsed = JSON.parse(localStorage.getItem(nativeAudioPrefsKey) || "null");
            return {
                route: typeof parsed?.route === "string" ? parsed.route : "",
                volume: Number.isFinite(Number(parsed?.volume))
                    ? Math.min(100, Math.max(0, Math.round(Number(parsed.volume))))
                    : 100
            };
        } catch {
            return { route: "", volume: 100 };
        }
    }

    function saveNativeAudioPreferences(next) {
        try {
            const previous = readNativeAudioPreferences();
            localStorage.setItem(nativeAudioPrefsKey, JSON.stringify({
                route: next.route ?? previous.route,
                volume: next.volume ?? previous.volume
            }));
        } catch {
            // Storage may be unavailable in private mode.
        }
    }

    async function selectNativeAudioRoute(plugin, id) {
        if (!plugin || !id) {
            return false;
        }

        try {
            const result = await plugin.selectAudioDevice({ id });
            return Boolean(result?.selected);
        } catch {
            return false;
        }
    }

    async function applyNativeAudioPreferences(plugin) {
        if (!plugin) {
            return;
        }

        const preferences = readNativeAudioPreferences();
        for (let attempt = 0; attempt < 6; attempt += 1) {
            try {
                const response = await plugin.getAudioDevices();
                const devices = Array.isArray(response?.devices) ? response.devices : [];
                let route = preferences.route;

                if (route && !devices.some((device) => device.id === route)) {
                    // Keep the saved route for when the headset returns, but
                    // use the speaker now so the user is not left without audio.
                    route = "Speakerphone";
                }

                if (route) {
                    const selected = await selectNativeAudioRoute(plugin, route);
                    if (!selected && route !== "Speakerphone") {
                        await selectNativeAudioRoute(plugin, "Speakerphone");
                    }
                }

                await plugin.setOutputVolume({ percent: preferences.volume });
                return;
            } catch {
                if (attempt < 5) {
                    await new Promise((resolve) => window.setTimeout(resolve, 1000));
                }
            }
        }
    }

    async function getNativeAudioDevices() {
        const plugin = nativeMediaPlugin();
        if (!plugin) {
            throw new Error("Ponte nativa de mídia indisponível.");
        }

        return JSON.stringify(await plugin.getAudioDevices());
    }

    async function selectNativeAudioDevice(id) {
        const plugin = nativeMediaPlugin();
        if (!plugin) {
            throw new Error("Ponte nativa de mídia indisponível.");
        }

        const result = await plugin.selectAudioDevice({ id });
        if (result?.selected) {
            saveNativeAudioPreferences({ route: id });
        }
        return result;
    }

    async function getNativeOutputVolume() {
        const plugin = nativeMediaPlugin();
        if (!plugin) {
            return 100;
        }

        return (await plugin.getOutputVolume()).percent;
    }

    async function setNativeOutputVolume(percent) {
        const plugin = nativeMediaPlugin();
        if (!plugin) {
            return;
        }

        const value = Math.min(100, Math.max(0, Math.round(Number(percent) || 0)));
        const result = await plugin.setOutputVolume({ percent: value });
        saveNativeAudioPreferences({ volume: value });
        return result;
    }

    Onda.nativeMediaPlugin = nativeMediaPlugin;
    Onda.isNativeMobile = isNativeMobile;
    Onda.startNativeCall = startNativeCall;
    Onda.stopNativeCall = stopNativeCall;
    Onda.setNativeMic = setNativeMic;
    Onda.setNativeCamera = setNativeCamera;
    Onda.getNativeCamera = getNativeCamera;
    Onda.getNativeCameraOptions = getNativeCameraOptions;
    Onda.switchNativeCamera = switchNativeCamera;
    Onda.setNativeCameraTorch = setNativeCameraTorch;
    Onda.setNativeCameraQuality = setNativeCameraQuality;
    Onda.startNativeScreenShare = startNativeScreenShare;
    Onda.stopNativeScreenShare = stopNativeScreenShare;
    Onda.getNativeScreenShare = getNativeScreenShare;
    Onda.setNativeScreenQuality = setNativeScreenQuality;
    Onda.getNativeRnnoise = getNativeRnnoise;
    Onda.setNativeRnnoise = setNativeRnnoise;
    Onda.registerNativeMicListener = registerNativeMicListener;
    Onda.getNativeMic = getNativeMic;
    Onda.registerExitGuard = registerExitGuard;
    Onda.setRoomExitGuard = setRoomExitGuard;
    Onda.getNativeAudioDevices = getNativeAudioDevices;
    Onda.selectNativeAudioDevice = selectNativeAudioDevice;
    Onda.getNativeOutputVolume = getNativeOutputVolume;
    Onda.setNativeOutputVolume = setNativeOutputVolume;
})();
