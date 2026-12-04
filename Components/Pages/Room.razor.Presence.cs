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
    private void StartServerPresenceLoop()
    {
        if (_presenceLoopTask is { IsCompleted: false })
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _presenceLoopCts = cts;
        Rooms.Touch(Code, Guest.Id);
        _presenceLoopTask = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
            try
            {
                while (await timer.WaitForNextTickAsync(cts.Token))
                {
                    if (_disposed || !_joined)
                    {
                        break;
                    }

                    Rooms.Touch(Code, Guest.Id);
                }
            }
            catch (OperationCanceledException)
            {
                // The room page is going away.
            }
        });
    }


    private void StopServerPresenceLoop()
    {
        var cts = _presenceLoopCts;
        _presenceLoopCts = null;
        _presenceLoopTask = null;
        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already stopped.
        }
    }


    private void TryRestorePresence()
    {
        if (_disposed || _presenceRejoinBusy)
        {
            return;
        }

        _presenceRejoinBusy = true;
        _ = InvokeAsync(async () =>
        {
            try
            {
                var result = Rooms.JoinRoom(Code, Guest.Id, Guest.AvatarTone, Guest.Name, _gatePassword, _deviceFingerprint);
                if (result.Status == JoinRoomStatus.Banned)
                {
                    ShowModerationNotice(new ModerationNoticeView(
                        "ban",
                        result.Ban?.Reason ?? result.Error,
                        result.Ban?.ExpiresAt,
                        result.Ban?.Permanent ?? true));
                    return;
                }
                if (result.Status == JoinRoomStatus.Success && result.Room is not null)
                {
                    _room = result.Room;
                    _presenceToken = result.PresenceToken ?? _presenceToken;
                    PresenceWatchdog.Track(Code, Guest.Id);
                    _self = result.Room.Participants.FirstOrDefault(p => p.Id == Guest.Id);
                    if (_self is not null)
                    {
                        _sessionExpired = false;
                        try
                        {
                            await JS.InvokeVoidAsync("onda.startPresenceHeartbeat", Code, Guest.Id, _presenceToken);
                        }
                        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
                        {
                            // Native mode already has its own heartbeat.
                        }

                        StateHasChanged();
                    }
                    else
                    {
                        _sessionExpired = true;
                        _ = DisableRoomExitGuardAsync();
                    }
                }
                else
                {
                    _sessionExpired = true;
                    _ = DisableRoomExitGuardAsync();
                }
            }
            catch
            {
                _sessionExpired = true;
                _ = DisableRoomExitGuardAsync();
            }
            finally
            {
                _presenceRejoinBusy = false;
            }
        });
    }


    [JSInvokable]
    public Task OnWebRtcSignal(string targetId, string payload)
    {
        if (!_disposed && _joined && !string.IsNullOrWhiteSpace(targetId) && targetId != Guest.Id)
        {
            Rooms.RelaySignal(Code, Guest.Id, targetId, payload);
        }

        return Task.CompletedTask;
    }


    [JSInvokable]
    public Task OnPageVisible()
    {
        if (_disposed || !_joined)
        {
            return Task.CompletedTask;
        }

        if (_self is null)
        {
            TryRestorePresence();
            return Task.CompletedTask;
        }

        _presenceHeartbeatStarted = true;
        _ = InvokeAsync(async () =>
        {
            try
            {
                await JS.InvokeVoidAsync("onda.startPresenceHeartbeat", Code, Guest.Id, _presenceToken);
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                // Native mode still sends its own heartbeat.
            }
        });
        return Task.CompletedTask;
    }


    /// <summary>
    /// Called when the connection comes back after the presence watchdog already
    /// removed this guest. Without the rejoin the participant would stay
    /// invisible for the rest of the circuit.
    /// </summary>
    private Task HandlePresenceRestoreAsync() => InvokeAsync(async () =>
    {
        if (_disposed || !_joined)
        {
            return;
        }

        try
        {
            var result = Rooms.JoinRoom(
                Code,
                Guest.Id,
                Guest.AvatarTone,
                Guest.Name,
                _joinPassword,
                _deviceFingerprint);
            if (result.Status != JoinRoomStatus.Success || result.Room is null)
            {
                return;
            }

            _presenceToken = result.PresenceToken ?? _presenceToken;
            ApplyRoom(result.Room, initial: false);
            await JS.InvokeVoidAsync("onda.startPresenceHeartbeat", Code, Guest.Id, _presenceToken);
            StateHasChanged();
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
        {
            // Sem o heartbeat restaurado, recarregar a página resolve.
        }
    });


    private async Task StopPresenceHeartbeatAsync()
    {
        _presenceHeartbeatStarted = false;
        try
        {
            await JS.InvokeVoidAsync("onda.stopPresenceHeartbeat");
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
        {
            // The native service handles presence in background mode.
        }
    }

}
