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

    private async Task TogglePipAsync()
    {
        try
        {
            var target = PipTarget;
            if (target is null)
            {
                Toasts.Show("Ainda não há ninguém na sala para mostrar.", ToastKind.Info, 5000);
                return;
            }

            var opened = await JS.InvokeAsync<bool>(
                "onda.toggleParticipantPip",
                new
                {
                    id = target.Id,
                    name = target.Name,
                    tone = target.ColorIndex,
                    speaking = target.Speaking,
                    follow = PipFollowsActiveSpeaker,
                    selfId = Guest.Id
                });

            if (!opened)
            {
                Toasts.Show(
                    "O picture-in-picture não está disponível neste navegador.",
                    ToastKind.Info,
                    6000);
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            Toasts.Show("Não foi possível abrir o picture-in-picture.", ToastKind.Error);
        }
    }



    private void FocusShare(string peerId) => FocusParticipant(peerId);



    private void FocusParticipant(string peerId)
    {
        if (string.IsNullOrWhiteSpace(peerId))
        {
            return;
        }

        _focusedPeerId = _focusedPeerId == peerId ? null : peerId;
        _panelOpen = false;
        _ = UpdatePipFocusAsync();
    }



    private async Task TogglePinnedPipAsync()
    {
        var focused = FocusedParticipant;
        if (focused is null || focused.Id == Guest.Id)
        {
            return;
        }

        _pinnedPipPeerId = _pinnedPipPeerId == focused.Id
            ? null
            : focused.Id;

        await UpdatePipFocusAsync();
    }



    private void ClearFocus()
    {
        _focusedPeerId = null;
        _pinnedPipPeerId = null;
        _ = UpdatePipFocusAsync();
    }



    private async Task UpdatePipFocusAsync()
    {
        try
        {
            var target = PipTarget;
            object? payload = target is null
                ? null
                : new
                {
                    id = target.Id,
                    name = target.Name,
                    tone = target.ColorIndex,
                    speaking = target.Speaking,
                    follow = PipFollowsActiveSpeaker,
                    selfId = Guest.Id
                };
            await JS.InvokeVoidAsync("onda.updatePipTarget", payload);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            // O circuito pode estar sendo encerrado durante a troca de foco.
        }

        try
        {
            if (_jsModule is not null)
            {
                await _jsModule.InvokeVoidAsync("setPipFocus", _pinnedPipPeerId);
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or ObjectDisposedException)
        {
            // A camada nativa ou o circuito pode não estar disponível.
        }
    }



    private async Task SetMediaFitAsync(bool contain)
    {
        if (_mediaFit == contain)
        {
            return;
        }

        _mediaFit = contain;
        try
        {
            await JS.InvokeVoidAsync("onda.setMediaFit", contain ? "contain" : "cover");
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
        {
            // The preference still applies to the current session.
        }
    }



    private async Task ToggleRoomFullscreenAsync()
    {
        try
        {
            var entered = await JS.InvokeAsync<bool>("onda.toggleFullscreen", ".room-app");
            if (!entered)
            {
                Toasts.Show("Este navegador não permitiu entrar em tela cheia.", ToastKind.Error);
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            Toasts.Show("Não foi possível alternar a tela cheia.", ToastKind.Error);
        }
    }



    private int GetVolume(string channel, string peerId)
    {
        var values = channel == ScreenChannel ? _screenVolumes : _voiceVolumes;
        return values.TryGetValue(peerId, out var value) ? value : 80;
    }



    private string VolumeIconFor(string peerId)
    {
        if (GetVolume(VoiceChannel, peerId) == 0 && GetVolume(ScreenChannel, peerId) == 0)
        {
            return "volume-off";
        }

        return GetVolume(VoiceChannel, peerId) == 0 ? "volume-off" : "volume";
    }



    private void ChangeVolume(string peerId, string channel, ChangeEventArgs args)
    {
        if (!int.TryParse(args.Value?.ToString(), out var value))
        {
            return;
        }

        SetVolume(peerId, channel, Math.Clamp(value, 0, 100));
    }



    private void ToggleMute(string peerId, string channel)
    {
        var current = GetVolume(channel, peerId);
        SetVolume(peerId, channel, current == 0 ? 80 : 0);
    }



    private void SetVolume(string peerId, string channel, int value)
    {
        var values = channel == ScreenChannel ? _screenVolumes : _voiceVolumes;
        values[peerId] = value;
        _ = ApplyVolumeAsync(peerId, channel, value);
        StateHasChanged();
    }



    private async Task ApplyVolumeAsync(string peerId, string channel, int value)
    {
        if (_jsModule is null)
        {
            return;
        }

        try
        {
            await _jsModule.InvokeVoidAsync("setPeerVolume", peerId, channel, value / 100.0);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            // Volume will be re-applied when the next audio track arrives.
        }
    }



    private async Task PushInitialVolumesAsync()
    {
        if (_jsModule is null || _room is null)
        {
            return;
        }

        foreach (var participant in _room.Participants.Where(p => p.Id != Guest.Id))
        {
            try
            {
                await _jsModule.InvokeVoidAsync("setPeerVolume", participant.Id, VoiceChannel, GetVolume(VoiceChannel, participant.Id) / 100.0);
                await _jsModule.InvokeVoidAsync("setPeerVolume", participant.Id, ScreenChannel, GetVolume(ScreenChannel, participant.Id) / 100.0);
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                break;
            }
        }
    }

}
