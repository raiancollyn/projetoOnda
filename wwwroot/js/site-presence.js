(function () {
    "use strict";
    const Onda = window.OndaModules = window.OndaModules || {};

    let presenceHeartbeatTimer = null;
    let presenceHeartbeatRoom = null;
    let presenceHeartbeatGuest = null;
    let presenceHeartbeatToken = null;
    let visibilityDotNetRef = null;
    let visibilityListenerInstalled = false;

    function registerVisibilityListener(dotNetRef) {
        visibilityDotNetRef = dotNetRef;
        if (visibilityListenerInstalled) {
            return;
        }

        visibilityListenerInstalled = true;
        document.addEventListener("visibilitychange", () => {
            if (!document.hidden && visibilityDotNetRef) {
                void visibilityDotNetRef.invokeMethodAsync("OnPageVisible").catch(() => {
                    // The Blazor circuit may be reconnecting.
                });
            }
        });
    }

    function stopPresenceHeartbeat() {
        if (presenceHeartbeatTimer) {
            clearTimeout(presenceHeartbeatTimer);
            presenceHeartbeatTimer = null;
        }
        presenceHeartbeatRoom = null;
        presenceHeartbeatGuest = null;
        presenceHeartbeatToken = null;
    }

    let roomTabTimer = null;
    let roomTabId = null;
    let roomTabRoom = null;

    function tabStorageId() {
        try {
            let id = sessionStorage.getItem("onda.tab-id");
            if (!id) {
                id = window.crypto && typeof crypto.randomUUID === "function"
                    ? crypto.randomUUID()
                    : String(Date.now()) + "-" + Math.random().toString(16).slice(2);
                sessionStorage.setItem("onda.tab-id", id);
            }
            return id;
        } catch {
            return null;
        }
    }

    function roomTabKey(roomId) {
        return "onda.tab." + roomId;
    }

    function startRoomTabHeartbeat() {
        if (roomTabTimer || !roomTabId || !roomTabRoom) {
            return;
        }

        const key = roomTabKey(roomTabRoom);
        roomTabTimer = setInterval(() => {
            try {
                localStorage.setItem(key, JSON.stringify({ id: roomTabId, ts: Date.now() }));
            } catch {
                // Storage bloqueado: o aviso de segunda aba e opcional.
            }
        }, 4000);
    }

    /**
     * Registra esta aba para a sala e devolve true quando a mesma sala ja esta
     * aberta em outra aba deste navegador. As duas abas compartilham o cookie de
     * identidade, entao microfone, camera e presenca ficam no mesmo participante.
     */
    let focusTrapHandler = null;
    let focusTrapPrevious = null;

    function focusableElements(container) {
        const selector = "a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex=\"-1\"])";
        return Array.from(container.querySelectorAll(selector)).filter((element) =>
            element.offsetWidth > 0 || element.offsetHeight > 0 || element === document.activeElement);
    }

    // Mantém o foco do teclado dentro do diálogo e devolve ao elemento anterior.
    function trapFocus(container) {
        if (!container) {
            return;
        }

        releaseFocus();
        focusTrapPrevious = document.activeElement instanceof HTMLElement ? document.activeElement : null;

        const items = focusableElements(container);
        (items[0] || container).focus({ preventScroll: true });

        focusTrapHandler = (event) => {
            if (event.key !== "Tab") {
                return;
            }

            const current = focusableElements(container);
            if (current.length === 0) {
                event.preventDefault();
                return;
            }

            const first = current[0];
            const last = current[current.length - 1];
            if (event.shiftKey && (document.activeElement === first || document.activeElement === container)) {
                event.preventDefault();
                last.focus({ preventScroll: true });
            } else if (!event.shiftKey && document.activeElement === last) {
                event.preventDefault();
                first.focus({ preventScroll: true });
            }
        };

        document.addEventListener("keydown", focusTrapHandler, true);
    }

    function releaseFocus() {
        if (!focusTrapHandler) {
            return;
        }

        document.removeEventListener("keydown", focusTrapHandler, true);
        focusTrapHandler = null;

        if (focusTrapPrevious && document.contains(focusTrapPrevious)) {
            focusTrapPrevious.focus({ preventScroll: true });
        }
        focusTrapPrevious = null;
    }

    function registerRoomTab(roomId) {        stopRoomTab();
        if (!roomId) {
            return false;
        }

        const id = tabStorageId();
        if (!id) {
            return false;
        }

        roomTabId = id;
        roomTabRoom = roomId;

        let otherTab = false;
        try {
            const raw = localStorage.getItem(roomTabKey(roomId));
            if (raw) {
                const parsed = JSON.parse(raw);
                otherTab = Boolean(parsed && parsed.id && parsed.id !== id &&
                    Date.now() - Number(parsed.ts || 0) < 8000);
            }
            localStorage.setItem(roomTabKey(roomId), JSON.stringify({ id, ts: Date.now() }));
        } catch {
            // Modo privado ou storage bloqueado: segue sem o aviso.
        }

        startRoomTabHeartbeat();
        return otherTab;
    }

    function stopRoomTab() {
        if (roomTabTimer) {
            clearInterval(roomTabTimer);
            roomTabTimer = null;
        }

        if (roomTabId && roomTabRoom) {
            try {
                const key = roomTabKey(roomTabRoom);
                const raw = localStorage.getItem(key);
                if (raw) {
                    const parsed = JSON.parse(raw);
                    if (parsed && parsed.id === roomTabId) {
                        localStorage.removeItem(key);
                    }
                }
            } catch {
                // Ignora storage bloqueado.
            }
        }

        roomTabId = null;
        roomTabRoom = null;
    }

    window.addEventListener("pagehide", () => {
        if (roomTabTimer) {
            clearInterval(roomTabTimer);
            roomTabTimer = null;
        }
    });

    window.addEventListener("pageshow", (event) => {
        if (event.persisted) {
            startRoomTabHeartbeat();
        }
    });

    function startPresenceHeartbeat(roomId, guestId, token) {
        stopPresenceHeartbeat();
        if (!roomId || !guestId) {
            return;
        }

        presenceHeartbeatRoom = roomId;
        presenceHeartbeatGuest = guestId;
        presenceHeartbeatToken = token || null;
        const ping = async () => {
            if (!presenceHeartbeatRoom || !presenceHeartbeatGuest) {
                return;
            }

            try {
                await fetch("/api/presence/heartbeat", {
                    method: "POST",
                    headers: {
                        "Content-Type": "application/json",
                        "X-Onda-Presence-Token": presenceHeartbeatToken || ""
                    },
                    body: JSON.stringify({
                        roomId: presenceHeartbeatRoom,
                        guestId: presenceHeartbeatGuest,
                        token: presenceHeartbeatToken
                    }),
                    keepalive: true
                });
            } catch {
                // The janitor will remove the participant if the app disappears.
            }

            if (presenceHeartbeatRoom) {
                presenceHeartbeatTimer = setTimeout(ping, 30000);
            }
        };

        void ping();
    }

    Onda.startPresenceHeartbeat = startPresenceHeartbeat;
    Onda.stopPresenceHeartbeat = stopPresenceHeartbeat;
    Onda.registerRoomTab = registerRoomTab;
    Onda.stopRoomTab = stopRoomTab;
    Onda.registerVisibilityListener = registerVisibilityListener;
    Onda.trapFocus = trapFocus;
    Onda.releaseFocus = releaseFocus;
})();
