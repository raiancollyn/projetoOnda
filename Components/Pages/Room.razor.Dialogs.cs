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
    private async Task LoadInstallContextAsync()
    {
        try
        {
            var context = await JS.InvokeAsync<RoomInstallContext>("onda.getInstallContext");
            if (context is null)
            {
                return;
            }

            _installDesktopApp = context.IsDesktopApp;
            _installStandalone = context.IsStandalone;
            _installMobile = context.IsMobile;
            _installContextLoaded = true;
            if (ShowCompanionAppOption)
            {
                _companionAppUrl = BuildCompanionAppUrl();
            }

            if (!_disposed)
            {
                StateHasChanged();
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            // Sem a detecção, não mostramos um botão que talvez não se aplique.
        }
    }


    private void OpenInstallDialog()
    {
        _showInstallDialog = true;
    }


    private void CloseInstallDialog() => _showInstallDialog = false;


    private async Task JoinFromGateAsync()
    {
        if (_joining || _roomInfo is null)
        {
            return;
        }

        _joining = true;
        _gateError = null;
        try
        {
            await Task.Delay(180);
            var result = Rooms.JoinRoom(Code, Guest.Id, Guest.AvatarTone, Guest.Name, _gatePassword, _deviceFingerprint);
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
            else
            {
                _gateError = result.Error ?? "Não foi possível entrar na sala.";
                _roomInfo = Rooms.GetRoomInfo(Code, Guest.Id) ?? _roomInfo;
            }
        }
        finally
        {
            _joining = false;
            StateHasChanged();
        }
    }


    private Task JoinWithoutPasswordAsync() => JoinRoomWithoutPasswordCoreAsync();


    private async Task JoinRoomWithoutPasswordCoreAsync()
    {
        if (_joining || _roomInfo is null)
        {
            return;
        }

        _joining = true;
        _gateError = null;
        try
        {
            await Task.Delay(140);
            var result = Rooms.JoinRoom(Code, Guest.Id, Guest.AvatarTone, Guest.Name, null, _deviceFingerprint);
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
            else
            {
                _gateError = result.Error ?? "Não foi possível entrar na sala.";
                _roomInfo = Rooms.GetRoomInfo(Code, Guest.Id) ?? _roomInfo;
            }
        }
        finally
        {
            _joining = false;
            StateHasChanged();
        }
    }


    private Task RefreshGateAsync()
    {
        _roomInfo = Rooms.GetRoomInfo(Code, Guest.Id);
        if (_roomInfo is null)
        {
            _notFound = true;
        }

        _gateError = null;
        StateHasChanged();
        return Task.CompletedTask;
    }


    private void ToggleSettingsMenu()
    {
        _shareMenuOpen = false;
        _settingsMenuOpen = !_settingsMenuOpen;
        if (_settingsMenuOpen && ShowCompanionAppOption)
        {
            _companionAppUrl = BuildCompanionAppUrl();
        }
    }


    private string BuildCompanionAppUrl()
    {
        var baseLink = $"onda://sala/{Uri.EscapeDataString(Code)}";
        var handoff = Rooms.CreateHandoffToken(Code, Guest.Id);
        return handoff.Success && !string.IsNullOrWhiteSpace(handoff.Token)
            ? $"{baseLink}?handoff={Uri.EscapeDataString(handoff.Token)}"
            : baseLink;
    }


    private void ToggleShareMenu()
    {
        _settingsMenuOpen = false;
        _shareMenuOpen = !_shareMenuOpen;
    }


    private void CloseRoomMenus()
    {
        _settingsMenuOpen = false;
        _shareMenuOpen = false;
    }


    private async Task OpenNotificationSettingsFromMenuAsync()
    {
        CloseRoomMenus();
        try
        {
            var json = await JS.InvokeAsync<string>("onda.getNotificationSettings");
            var loaded = JsonSerializer.Deserialize<NotificationSettingsView>(json, QualityJsonOptions);
            if (loaded is not null)
            {
                _joinSoundEnabled = loaded.JoinSound;
                _leaveSoundEnabled = loaded.LeaveSound;
                _messageSoundEnabled = loaded.MessageSound;
                _chatNotificationsEnabled = loaded.ChatNotifications;
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or JsonException)
        {
            // Keep the defaults if preferences cannot be read.
        }

        _showNotificationsDialog = true;
    }


    private void CloseNotificationSettings()
    {
        _showNotificationsDialog = false;
    }


    private async Task ToggleJoinSoundAsync(ChangeEventArgs args)
    {
        _joinSoundEnabled = args.Value is true;
        await SaveNotificationSettingsAsync();
    }


    private async Task ToggleLeaveSoundAsync(ChangeEventArgs args)
    {
        _leaveSoundEnabled = args.Value is true;
        await SaveNotificationSettingsAsync();
    }


    private async Task ToggleMessageSoundAsync(ChangeEventArgs args)
    {
        _messageSoundEnabled = args.Value is true;
        await SaveNotificationSettingsAsync();
    }


    private async Task ToggleChatNotificationsAsync(ChangeEventArgs args)
    {
        _chatNotificationsEnabled = args.Value is true;
        await SaveNotificationSettingsAsync();
    }


    private async Task SaveNotificationSettingsAsync()
    {
        if (_notificationSettingsBusy)
        {
            return;
        }

        _notificationSettingsBusy = true;
        StateHasChanged();
        try
        {
            var request = new NotificationSettingsRequest(
                _joinSoundEnabled,
                _leaveSoundEnabled,
                _messageSoundEnabled,
                _chatNotificationsEnabled);
            var json = JsonSerializer.Serialize(request, QualityJsonOptions);
            var response = await JS.InvokeAsync<string>("onda.saveNotificationSettings", json);
            var applied = JsonSerializer.Deserialize<NotificationSettingsView>(response, QualityJsonOptions);
            if (applied is not null)
            {
                _joinSoundEnabled = applied.JoinSound;
                _leaveSoundEnabled = applied.LeaveSound;
                _messageSoundEnabled = applied.MessageSound;
                _chatNotificationsEnabled = applied.ChatNotifications;
                if (request.ChatNotifications &&
                    !applied.ChatNotifications &&
                    !string.Equals(applied.Permission, "granted", StringComparison.Ordinal))
                {
                    Toasts.Show(
                        "As notificações do sistema não foram autorizadas neste dispositivo.",
                        ToastKind.Info,
                        6000);
                }
                else if (request.ChatNotifications &&
                         string.Equals(applied.Permission, "requested", StringComparison.Ordinal))
                {
                    Toasts.Show(
                        "Autorize as notificações do Onda no sistema para recebê-las.",
                        ToastKind.Info,
                        6000);
                }
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or JsonException)
        {
            Toasts.Show("Não foi possível salvar as preferências de notificação.", ToastKind.Error);
        }
        finally
        {
            _notificationSettingsBusy = false;
            StateHasChanged();
        }
    }


    private async Task TestChatNotificationAsync()
    {
        try
        {
            var sent = await JS.InvokeAsync<bool>(
                "onda.testChatNotification",
                "Onda",
                "Notificação de teste do chat.",
                _room?.Name ?? "Onda",
                Code);
            Toasts.Show(
                sent
                    ? "Notificação de teste enviada."
                    : "Não foi possível mostrar a notificação neste dispositivo.",
                sent ? ToastKind.Success : ToastKind.Error);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            Toasts.Show("Não foi possível testar a notificação.", ToastKind.Error);
        }
    }


    private void PlayRoomSound(string kind)
    {        _ = InvokeAsync(async () =>
        {
            try
            {
                await JS.InvokeVoidAsync("onda.playRoomSound", kind);
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                // The sound is optional and the circuit may be going away.
            }
        });
    }


    private void NotifyChat(ChatMessageView message)
    {
        _ = InvokeAsync(async () =>
        {
            try
            {
                await JS.InvokeVoidAsync(
                    "onda.showChatNotification",
                    message.SenderName,
                    message.Text,
                    _room?.Name ?? "Onda",
                    Code);
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                // Notifications are optional.
            }
        });
    }


    private void OpenInstallDialogFromMenu()
    {
        CloseRoomMenus();
        OpenInstallDialog();
    }


    private async Task OpenAudioSettingsFromMenuAsync()
    {
        CloseRoomMenus();
        await OpenAudioRouteDialogAsync();
    }


    private async Task OpenQualitySettingsFromMenu()
    {
        CloseRoomMenus();
        await OpenQualityDialog();
    }


    private async Task CopyRoomLinkFromMenuAsync()
    {
        CloseRoomMenus();
        await CopyRoomLinkAsync();
    }


    private async Task ShareRoomLinkFromMenuAsync()
    {
        CloseRoomMenus();
        if (_installDesktopApp)
        {
            _shareHubOpen = true;
            StateHasChanged();
            return;
        }

        await ShareRoomLinkAsync();
    }


    private void CloseShareHub()
    {
        _shareHubOpen = false;
    }


    private async Task ShareRoomLinkAsync()
    {
        try
        {
            var result = await JS.InvokeAsync<string>(
                "onda.shareRoomLink",
                new
                {
                    title = _room?.Name ?? "Onda",
                    text = $"Entre na sala {_room?.Name ?? "Onda"} no Onda.",
                    url = RoomUrl
                });

            if (string.IsNullOrEmpty(result) ||
                string.Equals(result, "unsupported", StringComparison.Ordinal))
            {
                await CopyRoomLinkAsync();
            }
            else if (string.Equals(result, "failed", StringComparison.Ordinal))
            {
                Toasts.Show("Não foi possível abrir o compartilhamento.", ToastKind.Error);
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            await CopyRoomLinkAsync();
        }
    }


    private async Task CopyRoomLinkAsync()
    {
        try
        {
            var copied = await JS.InvokeAsync<bool>("onda.copyText", RoomUrl);
            Toasts.Show(
                copied ? "Link copiado. Agora é só passar a onda." : "Não foi possível copiar o link.",
                copied ? ToastKind.Success : ToastKind.Error);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            Toasts.Show("Não foi possível copiar o link.", ToastKind.Error);
        }
    }


    [JSInvokable]
    public Task OnExitRequested()
    {
        return InvokeAsync(() =>
        {
            if (_disposed || !_joined)
            {
                return;
            }

            _showExitDialog = true;
            StateHasChanged();
        });
    }


    private Task RequestRoomExitAsync()
    {
        if (_leaveBusy)
        {
            return Task.CompletedTask;
        }

        _showExitDialog = true;
        StateHasChanged();
        return Task.CompletedTask;
    }


    private void CancelRoomExit() => _showExitDialog = false;


    [JSInvokable]
    public Task OnRefreshRequested()
    {
        return InvokeAsync(() =>
        {
            if (_disposed || !_joined)
            {
                return;
            }

            _showRefreshDialog = true;
            StateHasChanged();
        });
    }


    private void CancelRoomRefresh() => _showRefreshDialog = false;


    private void DismissSecondTabWarning() => _secondTabWarning = false;


    private async Task ConfirmRoomRefreshAsync()
    {
        _showRefreshDialog = false;
        await ReloadPageAsync();
    }


    private async Task ConfirmRoomExitAsync()
    {
        if (_leaveBusy)
        {
            return;
        }

        _showExitDialog = false;
        // Saída explícita: a próxima entrada pede a senha novamente.
        Rooms.RevokeRoomAccess(Code, Guest.Id);
        await DisableRoomExitGuardAsync();
        await LeaveRoomAsync();
    }


    private async Task DisableRoomExitGuardAsync()
    {
        if (!_exitGuardStarted)
        {
            return;
        }

        _exitGuardStarted = false;
        try
        {
            await JS.InvokeVoidAsync("onda.setRoomExitGuard", false);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
        {
            // The circuit or browser is already going away.
        }
    }


    private async Task LeaveRoomAsync()
    {
        if (_leaveBusy)
        {
            return;
        }

        _leaveBusy = true;
        try
        {
            StopServerPresenceLoop();

            // Remove a presença no servidor antes da limpeza de mídia: uma falha
            // ao descartar tracks/JS não pode deixar o participante "fantasma".
            Rooms.LeaveRoom(Code, Guest.Id, closeIfEmpty: true);
            _joined = false;

            await DisableRoomExitGuardAsync();
            await ReleaseWakeLockAsync();
            await StopPresenceHeartbeatAsync();
            await StopNativeCallAsync();

            if (_jsModule is not null)
            {
                try
                {
                    await _jsModule.InvokeVoidAsync("disposeRoom");
                }
                catch (Exception ex) when (ex is JSException or JSDisconnectedException)
                {
                    // Navigation can continue even if the media cleanup failed.
                }
            }
        }
        finally
        {
            _leaveBusy = false;
            Nav.NavigateTo("/");
        }
    }


    private async Task ReleaseWakeLockAsync()
    {
        _wakeLockRequested = false;
        try
        {
            await JS.InvokeVoidAsync("onda.setWakeLock", false);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
        {
            // Navigation or circuit teardown can make JS unavailable.
        }
    }


    private async Task StopNativeCallAsync()
    {
        if (!_nativeMedia)
        {
            return;
        }

        _nativeMedia = false;
        PresenceWatchdog.SetPreserve(false);
        try
        {
            await JS.InvokeVoidAsync("onda.stopNativeCall");
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
        {
            // The native service is also stopped when the app process exits.
        }
    }


    private void OpenNameDialog()
    {
        _nameDraft = Guest.Name;
        _nameError = null;
        _showNameDialog = true;
    }


    private void CloseNameDialog() => _showNameDialog = false;


    private Task SaveNameAsync()
    {
        if (!Guest.TrySetName(_nameDraft, out var error))
        {
            _nameError = error;
            return Task.CompletedTask;
        }

        if (_joined && _self is not null)
        {
            if (!Rooms.RenameParticipant(Code, Guest.Id, Guest.Name, out var renameError))
            {
                Toasts.Show(renameError ?? "Não foi possível atualizar seu nome.", ToastKind.Error);
                _showNameDialog = false;
                return Task.CompletedTask;
            }
        }

        _showNameDialog = false;
        Toasts.Show("Nome atualizado.", ToastKind.Success);
        return Task.CompletedTask;
    }

}
