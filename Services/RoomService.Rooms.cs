using Onda.Models;

namespace Onda.Services;

public sealed partial class RoomService
{
    private RoomState? EnsureRoomLocked(string code) => _lifecycle.Ensure(code);

    private void PersistEmptySinceLocked(RoomState room) => _lifecycle.PersistEmptySince(room);

    private void StartVisitLocked(RoomState room, ParticipantState participant) =>
        _lifecycle.StartVisit(room, participant);

    private void EndVisitLocked(RoomState room, string guestId, DateTimeOffset leftAt) =>
        _lifecycle.EndVisit(room, guestId, leftAt);

    private RoomView ToViewLocked(RoomState room, bool includeMessages = false) =>
        _lifecycle.ToView(room, includeMessages);

    private RoomSummaryView ToSummaryLocked(RoomState room) => _lifecycle.ToSummary(room);

    private void PersistOwnerLocked(RoomState room, DateTimeOffset now) =>
        _lifecycle.PersistOwner(room, now);

    private void PersistOwnerNameLocked(RoomState room, string ownerName, DateTimeOffset now) =>
        _lifecycle.PersistOwnerName(room, ownerName, now);


    public CreateRoomResult CreateRoom(string? rawName, string? password, string ownerId, string? ownerName)
    {
        CreateRoomResult result;
        lock (_sync)
        {
            result = _lifecycle.CreateRoom(rawName, password, ownerId, ownerName, _time.GetUtcNow());
        }

        if (result.Success)
        {
            RaiseLobbyChanged();
        }

        return result;
    }


    /// <summary>Returns null when the room does not exist.</summary>
    public RoomInfoView? GetRoomInfo(string? rawCode, string guestId)
    {
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            return null;
        }

        lock (_sync)
        {
            var room = _lifecycle.Ensure(code);
            return room is null ? null : _lifecycle.GetRoomInfo(room, guestId);
        }
    }


    /// <summary>Checks whether a room still exists without joining it.</summary>
    public bool RoomExists(string? rawCode)
    {
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            return false;
        }

        lock (_sync)
        {
            return _lifecycle.Ensure(code) is not null;
        }
    }


    public RoomView? GetSnapshot(string? rawCode)
    {
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            return null;
        }

        lock (_sync)
        {
            var room = _lifecycle.Ensure(code);
            return room is null ? null : _lifecycle.ToView(room);
        }
    }


    /// <summary>Only rooms with people inside are shown in the lobby.</summary>
    public IReadOnlyList<RoomSummaryView> GetActiveRooms()
    {
        lock (_sync)
        {
            return _lifecycle.GetActiveRooms();
        }
    }


    public JoinRoomResult JoinRoom(
        string? rawCode,
        string guestId,
        int avatarTone,
        string? guestName,
        string? password,
        string? deviceId = null)
    {
        if (string.IsNullOrWhiteSpace(guestId))
        {
            return new JoinRoomResult(JoinRoomStatus.InvalidInput, "Sessão inválida.", null);
        }

        if (!InputRules.TryNormalizeDisplayName(guestName, out var normalizedName, out var nameError))
        {
            return new JoinRoomResult(JoinRoomStatus.InvalidInput, nameError, null);
        }

        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            return new JoinRoomResult(JoinRoomStatus.NotFound, "Sala não encontrada.", null);
        }

        // O PBKDF2 (120k iterações) roda fora do lock global; só a leitura dos
        // dados da senha acontece sob lock.
        var passwordSnapshot = SnapshotPassword(code, guestId, password);

        JoinLifecycleOutcome outcome;
        lock (_sync)
        {
            var room = _lifecycle.Ensure(code);
            if (room is null)
            {
                return new JoinRoomResult(JoinRoomStatus.NotFound, "Essa sala não existe mais.", null);
            }

            outcome = _lifecycle.Join(
                room,
                code,
                guestId,
                normalizedName,
                avatarTone,
                password,
                deviceId,
                passwordSnapshot,
                _time.GetUtcNow());
        }

        if (outcome.ChatChanged)
        {
            RaiseChatChanged(code);
        }

        if (outcome.Changed)
        {
            RaiseRoomChanged(code);
            RaiseLobbyChanged();
        }

        return outcome.Result;
    }


    public void LeaveRoom(string? rawCode, string guestId, bool closeIfEmpty = false)
    {
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            return;
        }

        LifecycleOutcome outcome;
        lock (_sync)
        {
            var room = _lifecycle.Ensure(code);
            if (room is null)
            {
                return;
            }

            outcome = _lifecycle.Leave(room, guestId, _time.GetUtcNow());
        }

        if (outcome.Changed)
        {
            RaiseRoomChanged(code);
            RaiseLobbyChanged();
        }

        if (outcome.ChatChanged)
        {
            RaiseChatChanged(code);
        }
    }


    public bool RenameParticipant(string? rawCode, string guestId, string? rawName, out string? error)
    {
        error = null;
        if (!InputRules.TryNormalizeDisplayName(rawName, out var normalizedName, out error))
        {
            return false;
        }

        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            error = "Sala não encontrada.";
            return false;
        }

        LifecycleOutcome outcome;
        lock (_sync)
        {
            var room = _lifecycle.Ensure(code);
            if (room is null)
            {
                error = "Você não está mais nesta sala.";
                return false;
            }

            outcome = _lifecycle.Rename(room, guestId, normalizedName, _time.GetUtcNow());
        }

        error = outcome.Error;
        if (!outcome.Success)
        {
            return false;
        }

        if (outcome.Changed)
        {
            RaiseRoomChanged(code);
            RaiseLobbyChanged();
        }

        return true;
    }
}
