using Microsoft.AspNetCore.Components.Server.Circuits;

namespace Onda.Services;

/// <summary>
/// Removes a participant when the browser connection stays down for a short
/// grace period. Browsers do not always deliver unload beacons (closing a
/// private window, killing the process, mobile backgrounding), and waiting for
/// the Blazor circuit retention would leave a ghost in the room for minutes.
/// </summary>
public sealed class PresenceWatchdog : IAsyncDisposable
{
    private static readonly TimeSpan DisconnectGrace = TimeSpan.FromSeconds(30);

    private readonly RoomService _rooms;
    private readonly ILogger<PresenceWatchdog> _logger;
    private readonly object _gate = new();

    private string? _roomCode;
    private string? _guestId;
    private bool _preserve;
    private bool _connected = true;
    private bool _removed;
    private CancellationTokenSource? _pending;

    /// <summary>
    /// Raised when the client comes back after its presence was already removed.
    /// The room page rejoins so the guest does not stay invisible.
    /// </summary>
    public event Func<Task>? RestoreRequested;

    public PresenceWatchdog(RoomService rooms, ILogger<PresenceWatchdog> logger)
    {
        _rooms = rooms;
        _logger = logger;
    }

    /// <summary>Room and guest owned by this circuit.</summary>
    public void Track(string roomCode, string guestId)
    {
        lock (_gate)
        {
            _roomCode = roomCode;
            _guestId = guestId;
        }
    }

    /// <summary>
    /// Keeps presence while a native call is running: the Android service owns
    /// the microphone and its own lease, even if the WebView disconnects.
    /// </summary>
    public void SetPreserve(bool preserve)
    {
        lock (_gate)
        {
            _preserve = preserve;
        }
    }

    public void Detach()
    {
        lock (_gate)
        {
            CancelPendingLocked();
            _roomCode = null;
            _guestId = null;
            _preserve = false;
            _removed = false;
        }
    }

    public void MarkConnected()
    {
        Func<Task>? restore = null;

        lock (_gate)
        {
            _connected = true;
            CancelPendingLocked();

            if (_removed)
            {
                _removed = false;
                restore = RestoreRequested;
            }
        }

        if (restore is not null)
        {
            _ = InvokeRestoreAsync(restore);
        }
    }

    public void MarkDisconnected()
    {
        CancellationTokenSource cts;
        string roomCode;
        string guestId;

        lock (_gate)
        {
            if (!_connected)
            {
                return;
            }

            _connected = false;
            if (_roomCode is null || _guestId is null || _preserve)
            {
                return;
            }

            CancelPendingLocked();
            cts = new CancellationTokenSource();
            _pending = cts;
            roomCode = _roomCode;
            guestId = _guestId;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(DisconnectGrace, cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            lock (_gate)
            {
                if (_connected || _preserve ||
                    !string.Equals(_roomCode, roomCode, StringComparison.Ordinal) ||
                    !string.Equals(_guestId, guestId, StringComparison.Ordinal))
                {
                    return;
                }
            }

            _logger.LogInformation(
                "Presence for {Guest} in {Room} ended after a {Seconds}s disconnect.",
                guestId,
                roomCode,
                (int)DisconnectGrace.TotalSeconds);
            _rooms.LeaveRoom(roomCode, guestId);

            lock (_gate)
            {
                if (!_connected &&
                    string.Equals(_roomCode, roomCode, StringComparison.Ordinal) &&
                    string.Equals(_guestId, guestId, StringComparison.Ordinal))
                {
                    _removed = true;
                }
            }
        });
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            _connected = true;
            CancelPendingLocked();
            _roomCode = null;
            _guestId = null;
        }

        return ValueTask.CompletedTask;
    }

    private void CancelPendingLocked()
    {
        _pending?.Cancel();
        _pending?.Dispose();
        _pending = null;
    }

    private async Task InvokeRestoreAsync(Func<Task> restore)
    {
        try
        {
            await restore();
        }
        catch (Exception error)
        {
            _logger.LogWarning(error, "Could not restore presence after reconnecting.");
        }
    }
}

/// <summary>Feeds the connection state of the current circuit to the watchdog.</summary>
public sealed class PresenceCircuitHandler(PresenceWatchdog watchdog) : CircuitHandler
{
    public override Task OnConnectionDownAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        watchdog.MarkDisconnected();
        return Task.CompletedTask;
    }

    public override Task OnConnectionUpAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        watchdog.MarkConnected();
        return Task.CompletedTask;
    }

    public override Task OnCircuitClosedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        watchdog.Detach();
        return Task.CompletedTask;
    }
}
