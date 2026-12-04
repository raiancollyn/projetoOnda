using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Onda.Models;

namespace Onda.Services;

public sealed partial class RoomService
{
    public void RelaySignal(string? rawCode, string fromId, string toId, string payload)
    {
        if (string.IsNullOrWhiteSpace(fromId) ||
            string.IsNullOrWhiteSpace(toId) ||
            string.Equals(fromId, toId, StringComparison.Ordinal) ||
            payload.Length > MaxSignalPayloadLength)
        {
            return;
        }

        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            return;
        }

        lock (_sync)
        {
            if (!_rooms.TryGetValue(code, out var room) ||
                !room.Participants.ContainsKey(fromId) ||
                !room.Participants.ContainsKey(toId))
            {
                return;
            }
        }

        RaiseSignal(new RelaySignal(code, fromId, toId, payload));
    }


    private void RaiseRoomChanged(string roomId)
    {
        var handlers = RoomChanged;
        if (handlers is null)
        {
            return;
        }

        foreach (var callback in handlers.GetInvocationList())
        {
            try
            {
                ((Action<string>)callback)(roomId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "A room subscriber failed for {RoomCode}.", roomId);
            }
        }
    }


    private void RaiseChatChanged(string roomId)
    {
        var handlers = ChatChanged;
        if (handlers is null)
        {
            return;
        }

        foreach (var callback in handlers.GetInvocationList())
        {
            try
            {
                ((Action<string>)callback)(roomId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "A chat subscriber failed for {RoomCode}.", roomId);
            }
        }
    }


    private void RaiseLobbyChanged()
    {
        var handlers = LobbyChanged;
        if (handlers is null)
        {
            return;
        }

        foreach (var callback in handlers.GetInvocationList())
        {
            try
            {
                ((Action)callback)();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "A lobby subscriber failed.");
            }
        }
    }


    private void RaiseSignal(RelaySignal signal)
    {
        var handlers = SignalReceived;
        if (handlers is null)
        {
            return;
        }

        foreach (var callback in handlers.GetInvocationList())
        {
            try
            {
                ((Action<RelaySignal>)callback)(signal);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "A signal subscriber failed for {RoomCode}.", signal.RoomId);
            }
        }
    }

}
