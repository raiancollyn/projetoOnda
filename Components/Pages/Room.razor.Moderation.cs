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
    private bool IsPunishedNow(ParticipantView participant) =>
        participant.PunishedUntil is { } until && until > _moderationNow;


    private void OpenAdminDialog(ParticipantView participant)
    {
        if (_self?.IsOwner != true || participant.Id == Guest.Id)
        {
            return;
        }

        CloseRoomMenus();
        _moderationTarget = participant;
        _adminError = null;
        _adminKickReason = string.Empty;
        _adminBanReason = string.Empty;
        _adminPunishmentPreset = "15";
        _adminPunishmentCustom = "15";
        _adminBanPreset = "60";
        _adminBanCustom = "60";
        _showAdminDialog = true;
    }


    private void CloseAdminDialog()
    {
        if (_adminBusy)
        {
            return;
        }
        _showAdminDialog = false;
        _moderationTarget = null;
        _adminError = null;
    }


    private async Task ToggleAllBlocksAsync(ParticipantView target)
    {
        var allBlocked = target.MicBlocked && target.CameraBlocked &&
            target.ScreenBlocked && target.ChatBlocked && target.ScreenAudioBlocked;
        await SetBlockAsync(target, "all", !allBlocked);
    }


    private async Task SetBlockAsync(ParticipantView target, string action, bool blocked)
    {
        if (_adminBusy)
        {
            return;
        }

        _adminBusy = true;
        _adminError = null;
        try
        {
            if (!Rooms.SetBlock(Code, Guest.Id, target.Id, action, blocked, out var error))
            {
                _adminError = error;
                return;
            }

            RefreshAdminTarget();
        }
        finally
        {
            _adminBusy = false;
        }
    }


    private Task SetMicBlockAsync(ParticipantView target) =>
        SetBlockAsync(target, "mic", !target.MicBlocked);


    private Task SetCameraBlockAsync(ParticipantView target) =>
        SetBlockAsync(target, "camera", !target.CameraBlocked);


    private Task SetScreenBlockAsync(ParticipantView target) =>
        SetBlockAsync(target, "screen", !target.ScreenBlocked);


    private Task SetScreenAudioBlockAsync(ParticipantView target) =>
        SetBlockAsync(target, "screen-audio", !target.ScreenAudioBlocked);


    private Task SetChatBlockAsync(ParticipantView target) =>
        SetBlockAsync(target, "chat", !target.ChatBlocked);


    private async Task ApplyPunishmentAsync()
    {
        if (AdminTarget is not { } target || _adminBusy)
        {
            return;
        }

        if (!TryReadMinutes(_adminPunishmentPreset, _adminPunishmentCustom, 1, 10080, out var minutes))
        {
            _adminError = "Informe uma duração de castigo entre 1 minuto e 7 dias.";
            return;
        }

        _adminBusy = true;
        _adminError = null;
        try
        {
            if (!Rooms.SetPunishment(Code, Guest.Id, target.Id, minutes, remove: false, out var error))
            {
                _adminError = error;
                return;
            }
            RefreshAdminTarget();
        }
        finally
        {
            _adminBusy = false;
        }
    }


    private async Task RemovePunishmentAsync()
    {
        if (AdminTarget is not { } target || _adminBusy)
        {
            return;
        }

        _adminBusy = true;
        _adminError = null;
        try
        {
            if (!Rooms.SetPunishment(Code, Guest.Id, target.Id, null, remove: true, out var error))
            {
                _adminError = error;
                return;
            }
            RefreshAdminTarget();
        }
        finally
        {
            _adminBusy = false;
        }
    }


    private async Task KickParticipantAsync()
    {
        if (AdminTarget is not { } target || _adminBusy)
        {
            return;
        }

        _adminBusy = true;
        _adminError = null;
        try
        {
            if (!Rooms.KickParticipant(Code, Guest.Id, target.Id, _adminKickReason, out var error))
            {
                _adminError = error;
                return;
            }

            _showAdminDialog = false;
            _moderationTarget = null;
            Toasts.Show($"{target.Name} foi expulso da sala.", ToastKind.Success);
        }
        finally
        {
            _adminBusy = false;
        }
    }


    private async Task BanParticipantAsync()
    {
        if (AdminTarget is not { } target || _adminBusy)
        {
            return;
        }

        int? minutes;
        if (_adminBanPreset == "permanent")
        {
            minutes = null;
        }
        else if (!TryReadMinutes(_adminBanPreset, _adminBanCustom, 1, 525600, out var parsed))
        {
            _adminError = "Informe uma duração de banimento válida.";
            return;
        }
        else
        {
            minutes = parsed;
        }

        _adminBusy = true;
        _adminError = null;
        try
        {
            if (!Rooms.BanParticipant(
                    Code,
                    Guest.Id,
                    target.Id,
                    _adminBanReason,
                    minutes,
                    out _,
                    out var error))
            {
                _adminError = error;
                return;
            }

            _showAdminDialog = false;
            _moderationTarget = null;
            Toasts.Show($"{target.Name} foi banido da sala.", ToastKind.Success);
        }
        finally
        {
            _adminBusy = false;
        }
    }


    private async Task TransferOwnershipAsync()
    {
        if (AdminTarget is not { } target || _adminBusy)
        {
            return;
        }

        _adminBusy = true;
        _adminError = null;
        try
        {
            if (!Rooms.TransferOwnership(Code, Guest.Id, target.Id, out var error))
            {
                _adminError = error;
                return;
            }

            _showAdminDialog = false;
            _moderationTarget = null;
            Toasts.Show($"A administração agora é de {target.Name}.", ToastKind.Success);
        }
        finally
        {
            _adminBusy = false;
        }
    }


    private void RefreshAdminTarget()
    {
        var id = _moderationTarget?.Id;
        _moderationTarget = id is null
            ? null
            : _room?.Participants.FirstOrDefault(p => p.Id == id);
        if (_moderationTarget is null)
        {
            _showAdminDialog = false;
        }
    }


    private static bool TryReadMinutes(
        string? preset,
        string? custom,
        int min,
        int max,
        out int minutes)
    {
        minutes = 0;
        if (string.Equals(preset, "custom", StringComparison.Ordinal))
        {
            return int.TryParse(custom, out minutes) && minutes >= min && minutes <= max;
        }
        return int.TryParse(preset, out minutes) && minutes >= min && minutes <= max;
    }


    private async Task OpenBansFromMenu()
    {
        CloseRoomMenus();
        _adminError = null;
        _showBansDialog = true;
        _roomBans = Rooms.GetBans(Code, Guest.Id);
        await InvokeAsync(StateHasChanged);
    }


    private Task CloseBansDialogAsync()
    {
        _showBansDialog = false;
        _adminError = null;
        return Task.CompletedTask;
    }


    private async Task RemoveBanAsync(string banId)
    {
        if (_adminBusy)
        {
            return;
        }

        _adminBusy = true;
        _adminError = null;
        try
        {
            if (!Rooms.RemoveBan(Code, Guest.Id, banId, out var error))
            {
                _adminError = error;
                return;
            }
            _roomBans = Rooms.GetBans(Code, Guest.Id);
        }
        finally
        {
            _adminBusy = false;
        }
    }


    private void OpenRoomSettingsFromMenu()
    {
        if (_self?.IsOwner != true)
        {
            return;
        }

        CloseRoomMenus();
        _adminError = null;
        _adminRoomName = _room?.Name ?? string.Empty;
        _adminRoomMax = _room?.MaxParticipants ?? MediaSettings.EffectiveMaxParticipants;
        _showRoomSettingsDialog = true;
    }


    private void CloseRoomSettingsDialog()
    {
        if (_adminBusy)
        {
            return;
        }
        _showRoomSettingsDialog = false;
        _adminError = null;
    }


    private async Task SaveRoomSettingsAsync()
    {
        if (_adminBusy)
        {
            return;
        }

        _adminBusy = true;
        _adminError = null;
        try
        {
            if (!Rooms.UpdateRoomSettings(
                    Code,
                    Guest.Id,
                    _adminRoomName,
                    _adminRoomMax,
                    out var error))
            {
                _adminError = error;
                return;
            }

            _showRoomSettingsDialog = false;
            Toasts.Show("Configurações da sala atualizadas.", ToastKind.Success);
        }
        finally
        {
            _adminBusy = false;
        }
    }


    private string PunishmentRemaining(DateTimeOffset? until)
    {
        if (until is null)
        {
            return "0:00";
        }

        var remaining = until.Value - _moderationNow;
        if (remaining <= TimeSpan.Zero)
        {
            return "0:00";
        }
        if (remaining.TotalHours >= 1)
        {
            return $"{(int)remaining.TotalHours}:{remaining.Minutes:00}:{remaining.Seconds:00}";
        }
        return $"{remaining.Minutes}:{remaining.Seconds:00}";
    }


    private static string BanDurationLabel(DateTimeOffset? expiresAt, bool permanent)
    {
        if (permanent || expiresAt is null)
        {
            return "Permanente";
        }

        var remaining = expiresAt.Value - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            return "Expirado";
        }
        if (remaining.TotalDays >= 1)
        {
            return $"{(int)remaining.TotalDays} dia(s) restante(s)";
        }
        if (remaining.TotalHours >= 1)
        {
            return $"{(int)remaining.TotalHours} hora(s) restante(s)";
        }
        return $"{Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes))} minuto(s) restante(s)";
    }


    private string ParticipantStatusIcon(ParticipantView person)
    {
        if (IsPunishedNow(person))
        {
            return "clock";
        }
        if (person.MicBlocked)
        {
            return "mic-off";
        }
        if (person.ChatBlocked)
        {
            return "chat";
        }
        return person.MicOn ? "mic" : "mic-off";
    }


    private string ParticipantStatusText(ParticipantView person)
    {
        if (IsPunishedNow(person))
        {
            return $"De castigo · {PunishmentRemaining(person.PunishedUntil)}";
        }
        if (person.MicBlocked)
        {
            return "Microfone bloqueado";
        }
        if (person.ChatBlocked)
        {
            return "Chat bloqueado";
        }
        return person.Speaking
            ? "Falando agora"
            : person.MicOn ? "Microfone ligado" : "Silenciado";
    }


    private void ShowModerationNotice(ModerationNoticeView notice)
    {
        _moderationNotice = notice;
        _showModerationDialog = true;
        _joined = false;
        StopServerPresenceLoop();
        _moderationClockCts?.Cancel();
        _ = DisableRoomExitGuardAsync();
        _ = StopModeratedSessionAsync();
    }


    private bool TryShowModerationNotice()
    {
        if (_moderationNotice is not null)
        {
            return true;
        }

        var notice = Rooms.TakeNotice(Code, Guest.Id);
        if (notice is null)
        {
            return false;
        }

        ShowModerationNotice(notice);
        return true;
    }


    private async Task StopModeratedSessionAsync()
    {
        try
        {
            await StopPresenceHeartbeatAsync();
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
        }

        try
        {
            await StopNativeCallAsync();
        }
        catch
        {
            // A chamada nativa pode não estar ativa.
        }

        if (_jsModule is not null)
        {
            try
            {
                await _jsModule.InvokeVoidAsync("disposeRoom");
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException or ObjectDisposedException)
            {
            }
        }
    }


    private async Task FinishModerationExitAsync()
    {
        if (_moderationExitStarted)
        {
            return;
        }
        _moderationExitStarted = true;
        await DisableRoomExitGuardAsync();
        _showModerationDialog = false;
        await InvokeAsync(() => Nav.NavigateTo("/", forceLoad: true));
    }


    private async Task ApplySelfModerationAsync()
    {
        if (_self is null)
        {
            return;
        }

        try
        {
            if (_localMicOn && !CanUseMic)
            {
                if (_nativeMedia)
                {
                    await JS.InvokeVoidAsync("onda.setNativeMic", false);
                    await OnLocalMediaStateChanged(false, true, _localCameraOn, _localScreenOn, _localScreenWithAudio);
                }
                else if (_jsModule is not null)
                {
                    await _jsModule.InvokeVoidAsync("toggleMicrophone");
                }
            }

            if (_localCameraOn && !CanUseCamera)
            {
                if (_nativeMedia)
                {
                    await JS.InvokeAsync<bool>("onda.setNativeCamera", false);
                    await OnLocalMediaStateChanged(_localMicOn, true, false, _localScreenOn, _localScreenWithAudio);
                }
                else if (_jsModule is not null)
                {
                    await _jsModule.InvokeVoidAsync("toggleCamera");
                }
            }

            if (_localScreenOn && !CanUseScreen)
            {
                if (_nativeMedia)
                {
                    await JS.InvokeVoidAsync("onda.stopNativeScreenShare");
                    await OnLocalMediaStateChanged(_localMicOn, true, _localCameraOn, false, false);
                }
                else if (_jsModule is not null)
                {
                    await _jsModule.InvokeVoidAsync("toggleScreenShare");
                }
            }

            if (_localScreenWithAudio && !CanUseScreenAudio && _jsModule is not null)
            {
                var muted = await _jsModule.InvokeAsync<bool>("setScreenAudioEnabled", false);
                if (muted)
                {
                    _localScreenAudioEnabled = false;
                    await InvokeAsync(StateHasChanged);
                }
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            // O snapshot e o servidor continuam bloqueando a ação.
        }
    }


    private void StartModerationClock()    {
        _moderationClockCts?.Cancel();
        var cts = new CancellationTokenSource();
        _moderationClockCts = cts;
        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            try
            {
                while (await timer.WaitForNextTickAsync(cts.Token))
                {
                    if (_disposed)
                    {
                        return;
                    }

                    await InvokeAsync(() =>
                    {
                        _moderationNow = DateTimeOffset.UtcNow;
                        if (_room?.Participants.Any(p => p.IsPunished) == true)
                        {
                            StateHasChanged();
                        }
                    });
                }
            }
            catch (OperationCanceledException)
            {
                // Page disposed.
            }
        });
    }


    private static string StatusLabel(ParticipantView participant)
    {
        if (participant.Speaking)
        {
            return "Falando agora";
        }

        if (participant.ScreenOn)
        {
            return "Compartilhando a tela";
        }

        if (participant.CameraOn)
        {
            return "Câmera ligada";
        }

        return participant.MicOn ? "Microfone ligado" : "Silenciado";
    }


    private static string PeopleCountLabel(int count) =>
        count == 1 ? "1 pessoa" : $"{count} pessoas";

}
