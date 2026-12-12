using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Onda.Models;
using Onda.Services;

namespace Onda.Components.Pages;

public partial class Room
{
    private static readonly TimeSpan ReactionLifetime = TimeSpan.FromMilliseconds(2600);

    private void Announce(string message)
    {
        _liveAnnouncement = message;
    }

    private void HandleReaction(RoomReactionView reaction)
    {
        if (_disposed ||
            !_joined ||
            !string.Equals(reaction.RoomId, Code, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _ = InvokeAsync(async () =>
        {
            if (_disposed)
            {
                return;
            }

            var entry = new KeyValuePair<string, RoomReactionView>(
                Guid.NewGuid().ToString("N"),
                reaction);
            _floatingReactions.Add(entry);
            if (_floatingReactions.Count > 24)
            {
                _floatingReactions.RemoveAt(0);
            }

            Announce($"{reaction.GuestName} reagiu com {reaction.Emoji}.");
            StateHasChanged();

            await Task.Delay(ReactionLifetime);
            if (_disposed)
            {
                return;
            }

            _floatingReactions.RemoveAll(item => item.Key == entry.Key);
            StateHasChanged();
        });
    }

    private void ToggleReactionBar()
    {
        _reactionBarOpen = !_reactionBarOpen;
    }

    private async Task SendReactionAsync(string emoji)
    {
        _reactionBarOpen = false;
        if (!Rooms.SendReaction(Code, Guest.Id, emoji, out var error))
        {
            if (!string.IsNullOrWhiteSpace(error))
            {
                Toasts.Show(error, ToastKind.Info, 4000);
            }
        }

        await InvokeAsync(StateHasChanged);
    }

    private async Task ToggleHandAsync()
    {
        var raised = Rooms.ToggleHand(Code, Guest.Id);
        if (raised is null)
        {
            return;
        }

        Announce(raised.Value ? "Sua mão está levantada." : "Sua mão foi abaixada.");
        await InvokeAsync(StateHasChanged);
    }

    private async Task ToggleRoomLockAsync()
    {
        if (_adminBusy || _room is null)
        {
            return;
        }

        _adminBusy = true;
        _adminError = null;
        try
        {
            var locked = !_room.IsLocked;
            if (!Rooms.SetLocked(Code, Guest.Id, locked, out var error))
            {
                _adminError = error;
                return;
            }

            Toasts.Show(
                locked ? "A sala está bloqueada para novas entradas." : "A sala está aberta novamente.",
                ToastKind.Success);
        }
        finally
        {
            _adminBusy = false;
            await InvokeAsync(StateHasChanged);
        }
    }

    private async Task MuteAllAsync()
    {
        if (_adminBusy)
        {
            return;
        }

        _adminBusy = true;
        _adminError = null;
        try
        {
            if (!Rooms.MuteAllParticipants(Code, Guest.Id, out var error))
            {
                _adminError = error;
                return;
            }

            Toasts.Show("Todos os microfones foram silenciados.", ToastKind.Success);
        }
        finally
        {
            _adminBusy = false;
            await InvokeAsync(StateHasChanged);
        }
    }

    /// <summary>
    /// Chamado pelo Render depois de aplicar um snapshot. Quando o administrador
    /// pede "silenciar todos", cada cliente desliga o próprio microfone uma vez.
    /// </summary>
    private Task ApplyMuteAllIfNeededAsync()
    {
        var requestedAt = _room?.MuteAllRequestedAt;
        if (requestedAt is null || _lastMuteAllApplied == requestedAt)
        {
            return Task.CompletedTask;
        }

        _lastMuteAllApplied = requestedAt;
        if (_self?.IsOwner == true || !_localMicOn)
        {
            return Task.CompletedTask;
        }

        Announce("O administrador silenciou os microfones.");
        return MuteLocalMicrophoneAsync();
    }

    private async Task MuteLocalMicrophoneAsync()
    {
        try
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
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
        {
            // O próximo snapshot ou o botão de microfone resolve.
        }
    }

    private async Task PickChatFileAsync()
    {
        try
        {
            await JS.InvokeVoidAsync("onda.openChatFilePicker");
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
        {
            Toasts.Show("Não foi possível abrir o seletor de arquivos.", ToastKind.Error);
        }
    }

    [JSInvokable]
    public Task OnConnectionQuality(string quality)
    {
        if (!_disposed && _joined)
        {
            Rooms.SetConnectionQuality(Code, Guest.Id, quality);
        }

        return Task.CompletedTask;
    }

    [JSInvokable]
    public Task OnAttachmentUploaded(string fileName)
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        Announce($"{fileName} foi enviado.");
        _ = InvokeAsync(StateHasChanged);
        return Task.CompletedTask;
    }

    [JSInvokable]
    public Task OnAttachmentUploadFailed(string message)
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        Toasts.Show(
            string.IsNullOrWhiteSpace(message) ? "Não foi possível enviar o arquivo." : message,
            ToastKind.Error,
            6000);
        return Task.CompletedTask;
    }
}
