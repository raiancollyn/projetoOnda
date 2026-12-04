using Onda.Models;

namespace Onda.Services;

public sealed partial class RoomService
{
    /// <summary>
    /// Creates a short-lived, one-time token that lets the desktop app continue
    /// as the current guest (including room ownership).
    /// </summary>
    public CreateHandoffResult CreateHandoffToken(string? rawCode, string guestId)
    {
        if (string.IsNullOrWhiteSpace(guestId))
        {
            return new CreateHandoffResult(false, null, "Sessão inválida.");
        }

        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            return new CreateHandoffResult(false, null, "Sala inválida.");
        }

        lock (_sync)
        {
            var room = EnsureRoomLocked(code);
            if (room is null)
            {
                return new CreateHandoffResult(false, null, "Essa sala não existe mais.");
            }

            if (!room.Participants.TryGetValue(guestId, out var participant))
            {
                return new CreateHandoffResult(false, null, "Você não está mais na sala.");
            }

            if (!_handoffs.TryCreate(
                room.Id,
                guestId,
                participant.Name,
                participant.AvatarTone,
                out var token,
                out var error))
            {
                return new CreateHandoffResult(false, null, error);
            }

            return new CreateHandoffResult(true, token, null);
        }
    }


    /// <summary>
    /// Consumes a handoff token and transfers the previous guest identity,
    /// ownership and room access to the desktop session.
    /// </summary>
    public RedeemHandoffResult RedeemHandoffToken(string? rawCode, string? token, string newGuestId)
    {
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(newGuestId))
        {
            return new RedeemHandoffResult(false, null, 0, "Token de transferência inválido.");
        }

        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            return new RedeemHandoffResult(false, null, 0, "Sala inválida.");
        }

        var now = _time.GetUtcNow();
        var changed = false;
        RedeemHandoffResult result;

        lock (_sync)
        {
            var room = EnsureRoomLocked(code);
            if (!_handoffs.TryRedeem(token, room?.Id ?? string.Empty, out var ticket, out var error))
            {
                return new RedeemHandoffResult(false, null, 0, error);
            }

            if (room is null || ticket is null)
            {
                return new RedeemHandoffResult(false, null, 0, "A sala da transferência não existe mais.");
            }

            if (!room.Participants.TryGetValue(ticket.GuestId, out _) ||
                string.Equals(ticket.GuestId, newGuestId, StringComparison.Ordinal))
            {
                return new RedeemHandoffResult(false, null, 0, "A sessão anterior não está mais disponível.");
            }

            EndVisitLocked(room, ticket.GuestId, now);
            room.Participants.Remove(ticket.GuestId);
            room.RevokedGuestIds.Add(ticket.GuestId);
            room.HandoffBypassGuestIds.Add(newGuestId);

            if (string.Equals(room.OwnerId, ticket.GuestId, StringComparison.Ordinal))
            {
                room.OwnerId = newGuestId;
                room.OwnerName = ticket.Name;
                PersistOwnerNameLocked(room, ticket.Name, now);
            }

            if (room.Participants.Count == 0)
            {
                room.EmptySince = now;
            }

            PersistEmptySinceLocked(room);
            room.LastActivityAt = now;
            changed = true;
            result = new RedeemHandoffResult(true, ticket.Name, ticket.AvatarTone, null);
        }

        if (changed)
        {
            _logger.LogInformation("Room {RoomCode} handoff redeemed by a new desktop session.", code);
            RaiseRoomChanged(code);
            RaiseLobbyChanged();
        }

        return result;
    }
}
