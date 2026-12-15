using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using Onda.Models;
using Onda.Services;
using Onda.Components.Shared;

namespace Onda.Components.Pages;

public partial class Room
{
    protected override async Task OnInitializedAsync()
    {
        Code = InputRules.NormalizeRoomCode(Code) ?? Code;
        Rooms.RoomChanged += HandleRoomChanged;
        Rooms.ChatChanged += HandleChatChanged;
        Rooms.SignalReceived += HandleSignal;
        Rooms.ReactionReceived += HandleReaction;

        if (!string.IsNullOrWhiteSpace(Handoff))
        {
            var handoff = Rooms.RedeemHandoffToken(Code, Handoff, Guest.Id);
            if (handoff.Success)
            {
                Guest.RestoreHandoffIdentity(handoff.Name ?? Guest.Name, handoff.AvatarTone);
                // O servidor libera a senha para este convidado (HandoffBypassGuestIds).
                Toasts.Show("Sessão transferida para o Onda Desktop.", ToastKind.Success);
            }
            else
            {
                Toasts.Show(
                    handoff.Error ?? "Não foi possível transferir a sessão.",
                    ToastKind.Error,
                    6000);
            }
        }

        _roomInfo = Rooms.GetRoomInfo(Code, Guest.Id);
        if (_roomInfo is null)
        {
            _notFound = true;
            _isLoading = false;
            return;
        }

        try
        {
            _deviceFingerprint = await JS.InvokeAsync<string>("onda.getDeviceFingerprint");
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
        {
            _deviceFingerprint = Guest.DeviceId;
        }
        if (string.IsNullOrWhiteSpace(_deviceFingerprint))
        {
            _deviceFingerprint = Guest.DeviceId;
        }

        if (Rooms.GetActiveBan(Code, _deviceFingerprint) is { } activeBan)
        {
            ShowModerationNotice(new ModerationNoticeView(
                "ban",
                activeBan.Reason,
                activeBan.ExpiresAt,
                activeBan.Permanent));
            _isLoading = false;
            return;
        }

        // Tenta entrar mesmo em sala com senha: o servidor aceita quando este
        // convidado já validou a senha atual (reentrada após restart ou F5).
        if (!_roomInfo.IsFull)
        {
            var result = Rooms.JoinRoom(
                Code,
                Guest.Id,
                Guest.AvatarTone,
                Guest.Name,
                null,
                _deviceFingerprint);
            if (result.Status == JoinRoomStatus.Success && result.Room is not null)
            {
                EnterRoom(result);
            }
            else if (result.Status == JoinRoomStatus.Banned)
            {
                ShowModerationNotice(new ModerationNoticeView(
                    "ban",
                    result.Ban?.Reason ?? result.Error,
                    result.Ban?.ExpiresAt,
                    result.Ban?.Permanent ?? true));
            }
            else if (result.Status != JoinRoomStatus.WrongPassword)
            {
                _roomInfo = Rooms.GetRoomInfo(Code, Guest.Id) ?? _roomInfo;
                _gateError = result.Error ?? "Não foi possível entrar na sala.";
            }
            else
            {
                // Senha necessária: mostra o gate sem erro na primeira visita.
                _roomInfo = Rooms.GetRoomInfo(Code, Guest.Id) ?? _roomInfo;
            }
        }

        _isLoading = false;
        await Task.CompletedTask;
    }


    private void EnterRoom(JoinRoomResult result)
    {
        if (result.Room is null)
        {
            return;
        }

        _presenceToken = result.PresenceToken ?? _presenceToken;
        PresenceWatchdog.Track(Code, Guest.Id);
        PresenceWatchdog.RestoreRequested -= HandlePresenceRestoreAsync;
        PresenceWatchdog.RestoreRequested += HandlePresenceRestoreAsync;
        _joinPassword = string.IsNullOrEmpty(_gatePassword) ? null : _gatePassword;
        ApplyRoom(result.Room, initial: true);
        _messages = result.Room.Messages;
        _lastMessageId = _messages.Count > 0 ? _messages[^1].Id : null;
        _joined = true;
        _gatePassword = string.Empty;
        _gateError = null;
        _showGatePassword = false;
        StartServerPresenceLoop();
        StartModerationClock();
    }


    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender && _mediaFit is null)
        {
            try
            {
                var savedFit = await JS.InvokeAsync<string?>("onda.getMediaFit");
                if (savedFit is "contain" or "cover")
                {
                    _mediaFit = savedFit == "contain";
                    StateHasChanged();
                }
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
            {
                // No saved preference; keep the per-content default.
            }
        }

        if (!_handoffUrlCleared && !string.IsNullOrWhiteSpace(Handoff))
        {
            _handoffUrlCleared = true;
            try
            {
                await JS.InvokeVoidAsync("history.replaceState", null, "", $"/sala/{Code}");
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                // The URL is cosmetic; the token is already single-use.
            }
        }

        if (_joined && !_presenceHeartbeatStarted)
        {
            _presenceHeartbeatStarted = true;
            try
            {
                await JS.InvokeVoidAsync("onda.startPresenceHeartbeat", Code, Guest.Id, _presenceToken);
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                // Native mode still sends its own heartbeat.
            }
        }

        if (_joined && !_visibilityListenerInstalled)
        {
            _visibilityListenerInstalled = true;
            try
            {
                _dotNetRef ??= DotNetObjectReference.Create(this);
                await JS.InvokeVoidAsync("onda.registerVisibilityListener", _dotNetRef);
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                _visibilityListenerInstalled = false;
            }
        }

        if (_joined && !_exitGuardStarted)
        {
            _exitGuardStarted = true;
            try
            {
                _dotNetRef ??= DotNetObjectReference.Create(this);
                await JS.InvokeVoidAsync("onda.registerExitGuard", _dotNetRef);
                await JS.InvokeVoidAsync("onda.setRoomExitGuard", true);
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                _exitGuardStarted = false;
            }
        }

        if (_disposed || !_joined)
        {
            if (_scrollChatPending)
            {
                await ScrollChatAsync();
            }

            return;
        }

        if (!_wakeLockRequested)
        {
            _wakeLockRequested = true;
            try
            {
                await JS.InvokeVoidAsync("onda.setWakeLock", true);
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                // A tela pode continuar apagando em navegadores sem Wake Lock.
            }
        }

        if (!_browserChecked)
        {
            _browserChecked = true;
            try
            {
                _isFirefox = await JS.InvokeAsync<bool>("onda.isFirefox");
                StateHasChanged();
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                // A página continua funcionando mesmo sem a detecção do navegador.
            }
        }

        if (!_installContextLoaded)
        {
            await LoadInstallContextAsync();
        }

        if (!_jsReady && !_jsInitializing && _jsError is null)
        {
            await InitializeInteropAsync();
        }

        if (_jsReady)
        {
            if (!_attachmentUploaderReady && _dotNetRef is not null)
            {
                _attachmentUploaderReady = true;
                try
                {
                    await JS.InvokeVoidAsync("onda.registerAttachmentUploader", _dotNetRef);
                }
                catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
                {
                    _attachmentUploaderReady = false;
                }
            }

            if (!_pipStateListenerReady && _dotNetRef is not null)
            {
                _pipStateListenerReady = true;
                try
                {
                    await JS.InvokeVoidAsync("onda.registerPipStateListener", _dotNetRef);
                }
                catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
                {
                    _pipStateListenerReady = false;
                }
            }

            await ReconcilePeersAsync();
            await SyncMediaElementsAsync();
        }

        if (_joined && !_secondTabChecked && _jsReady)
        {
            _secondTabChecked = true;
            try
            {
                _secondTabWarning = await JS.InvokeAsync<bool>("onda.registerRoomTab", Code);
                if (_secondTabWarning)
                {
                    StateHasChanged();
                }
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
            {
                // O aviso de segunda aba é opcional.
            }
        }

        if (_scrollChatPending)
        {
            await ScrollChatAsync();
        }
    }


    private async Task GoHomeAsync()
    {
        await LeaveRoomAsync();
    }


    private async Task ReloadPageAsync()
    {
        await DisableRoomExitGuardAsync();
        try
        {
            await JS.InvokeVoidAsync("onda.reloadPage");
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            Nav.NavigateTo(RoomUrl, forceLoad: true);
        }
    }


    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        PresenceWatchdog.RestoreRequested -= HandlePresenceRestoreAsync;
        PresenceWatchdog.Detach();
        StopServerPresenceLoop();
        StopScreenStatsLoop();
        _moderationClockCts?.Cancel();
        _moderationClockCts = null;
        Rooms.RoomChanged -= HandleRoomChanged;
        Rooms.ChatChanged -= HandleChatChanged;
        Rooms.SignalReceived -= HandleSignal;
        Rooms.ReactionReceived -= HandleReaction;

        var preserveNativeCall = _nativeMedia;
        if (_joined && !preserveNativeCall)
        {
            Rooms.LeaveRoom(Code, Guest.Id);
            _joined = false;
        }

        await DisableRoomExitGuardAsync();
        await ReleaseWakeLockAsync();
        await StopPresenceHeartbeatAsync();

        if (!preserveNativeCall)
        {
            try
            {
                await JS.InvokeVoidAsync("onda.closeActivePip");
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException
                or InvalidOperationException or ObjectDisposedException or TaskCanceledException)
            {
                // O PiP pode já ter sido fechado pelo sistema.
            }
        }

        try
        {
            await JS.InvokeVoidAsync("onda.stopRoomTab");
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException
            or ObjectDisposedException or TaskCanceledException)
        {
            // A marca da aba é opcional.
        }

        if (!preserveNativeCall)
        {
            await StopNativeCallAsync();

            if (_jsModule is not null)
            {
                try
                {
                    await _jsModule.InvokeVoidAsync("disposeRoom");
                }
                catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
                {
                    // The circuit may already be disconnected.
                }
            }
        }

        if (_jsModule is not null)
        {
            try
            {
                await _jsModule.DisposeAsync();
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
            {
                // Ignore teardown failures.
            }
        }

        _dotNetRef?.Dispose();
    }

}
