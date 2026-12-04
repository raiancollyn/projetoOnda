using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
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

        var now = _time.GetUtcNow();
        lock (_sync)
        {
            PruneHandoffsLocked(now);

            var room = EnsureRoomLocked(code);
            if (room is null)
            {
                return new CreateHandoffResult(false, null, "Essa sala não existe mais.");
            }

            if (!room.Participants.TryGetValue(guestId, out var participant))
            {
                return new CreateHandoffResult(false, null, "Você não está mais na sala.");
            }

            if (_handoffs.Count >= MaxHandoffTokens)
            {
                return new CreateHandoffResult(false, null, "Muitas transferências em andamento. Tente novamente.");
            }

            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            _handoffs[token] = new HandoffState
            {
                RoomId = room.Id,
                GuestId = guestId,
                Name = participant.Name,
                AvatarTone = participant.AvatarTone,
                ExpiresAt = now + HandoffLifetime
            };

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
            PruneHandoffsLocked(now);

            if (!_handoffs.TryGetValue(token, out var handoff))
            {
                return new RedeemHandoffResult(false, null, 0, "Este link de transferência expirou ou já foi usado.");
            }

            if (handoff.ExpiresAt <= now)
            {
                _handoffs.Remove(token);
                return new RedeemHandoffResult(false, null, 0, "Este link de transferência expirou.");
            }

            var room = EnsureRoomLocked(code);
            if (room is null ||
                !string.Equals(room.Id, handoff.RoomId, StringComparison.OrdinalIgnoreCase))
            {
                _handoffs.Remove(token);
                return new RedeemHandoffResult(false, null, 0, "A sala da transferência não existe mais.");
            }

            if (!room.Participants.TryGetValue(handoff.GuestId, out var previous) ||
                string.Equals(handoff.GuestId, newGuestId, StringComparison.Ordinal))
            {
                _handoffs.Remove(token);
                return new RedeemHandoffResult(false, null, 0, "A sessão anterior não está mais disponível.");
            }

            _handoffs.Remove(token);
            EndVisitLocked(room, handoff.GuestId, now);
            room.Participants.Remove(handoff.GuestId);
            room.RevokedGuestIds.Add(handoff.GuestId);
            room.HandoffBypassGuestIds.Add(newGuestId);

            if (string.Equals(room.OwnerId, handoff.GuestId, StringComparison.Ordinal))
            {
                room.OwnerId = newGuestId;
                room.OwnerName = previous.Name;
                PersistOwnerNameLocked(room, previous.Name, now);
            }

            if (room.Participants.Count == 0)
            {
                room.EmptySince = now;
            }

            PersistEmptySinceLocked(room);
            room.LastActivityAt = now;
            changed = true;
            result = new RedeemHandoffResult(true, previous.Name, previous.AvatarTone, null);
        }

        if (changed)
        {
            _logger.LogInformation("Room {RoomCode} handoff redeemed by a new desktop session.", code);
            RaiseRoomChanged(code);
            RaiseLobbyChanged();
        }

        return result;
    }


    private void PruneHandoffsLocked(DateTimeOffset now)
    {
        foreach (var expired in _handoffs
            .Where(pair => pair.Value.ExpiresAt <= now)
            .Select(pair => pair.Key)
            .ToArray())
        {
            _handoffs.Remove(expired);
        }
    }

}
