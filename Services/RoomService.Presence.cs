using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Onda.Models;

namespace Onda.Services;

public sealed partial class RoomService
{
    public void UpdateMediaState(
        string? rawCode,
        string guestId,
        bool micOn,
        bool cameraOn,
        bool screenOn,
        bool screenWithAudio)
    {
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            return;
        }

        var changed = false;
        lock (_sync)
        {
            if (!_rooms.TryGetValue(code, out var room) ||
                !room.Participants.TryGetValue(guestId, out var participant))
            {
                return;
            }

            var punished = participant.PunishedUntil is { } until && until > _time.GetUtcNow();
            micOn = micOn && !participant.MicBlocked && !punished;
            cameraOn = cameraOn && !participant.CameraBlocked && !punished;
            screenOn = screenOn && !participant.ScreenBlocked && !punished;
            screenWithAudio = screenOn && screenWithAudio && !participant.ScreenAudioBlocked;

            changed =
                participant.MicOn != micOn ||
                participant.CameraOn != cameraOn ||
                participant.ScreenOn != screenOn ||
                participant.ScreenWithAudio != screenWithAudio;

            participant.MicOn = micOn;
            participant.CameraOn = cameraOn;
            participant.ScreenOn = screenOn;
            participant.ScreenWithAudio = screenOn && screenWithAudio;
            if (!micOn)
            {
                participant.Speaking = false;
            }

            participant.LastSeen = _time.GetUtcNow();
            if (participant.NativeMediaActiveUntil is not null)
            {
                participant.NativeMediaActiveUntil = participant.LastSeen.Add(NativeMediaLease);
            }
            if (changed)
            {
                room.LastActivityAt = participant.LastSeen;
            }
        }

        if (changed)
        {
            RaiseRoomChanged(code);
        }
    }


    public void UpdateSpeaking(string? rawCode, string guestId, bool speaking)
    {
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            return;
        }

        var changed = false;
        lock (_sync)
        {
            if (_rooms.TryGetValue(code, out var room) &&
                room.Participants.TryGetValue(guestId, out var participant) &&
                participant.Speaking != speaking)
            {
                participant.Speaking = speaking && participant.MicOn;
                changed = true;
                room.LastActivityAt = _time.GetUtcNow();
            }
        }

        if (changed)
        {
            RaiseRoomChanged(code);
        }
    }


    /// <summary>Heartbeat from an open room page. Does not resurrect removed participants.</summary>
    public void Touch(string? rawCode, string guestId)
    {
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            return;
        }

        lock (_sync)
        {
            if (_rooms.TryGetValue(code, out var room) &&
                room.Participants.TryGetValue(guestId, out var participant))
            {
                participant.LastSeen = _time.GetUtcNow();
            }
        }
    }


    /// <summary>
    /// Heartbeat vindo do próprio cliente (navegador). Diferente de
    /// <see cref="Touch"/>, também renova o prazo máximo de presença.
    /// </summary>
    public void TouchFromClient(string? rawCode, string guestId)
    {
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            return;
        }

        lock (_sync)
        {
            if (_rooms.TryGetValue(code, out var room) &&
                room.Participants.TryGetValue(guestId, out var participant))
            {
                var now = _time.GetUtcNow();
                participant.LastSeen = now;
                participant.LastClientSeen = now;
            }
        }
    }


    /// <summary>
    /// True when <paramref name="token"/> is the presence secret issued to this
    /// participant. Presence endpoints use it for clients that have no identity
    /// cookie, such as the Android call service.
    /// </summary>
    public bool IsPresenceTokenValid(string? rawCode, string guestId, string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(guestId))
        {
            return false;
        }

        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null)
        {
            return false;
        }

        lock (_sync)
        {
            if (!_rooms.TryGetValue(code, out var room) ||
                !room.Participants.TryGetValue(guestId, out var participant) ||
                string.IsNullOrEmpty(participant.PresenceToken))
            {
                return false;
            }

            return CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(participant.PresenceToken),
                System.Text.Encoding.UTF8.GetBytes(token));
        }
    }


    /// <summary>
    /// True when the native service may (re)create this participant: the room
    /// exists and the guest is not present. The call service keeps its presence
    /// token in memory, so after a process restart (participants are in-memory)
    /// it can re-adopt the same token instead of being locked out mid-call.
    /// </summary>
    public bool CanCreateNativePresence(string? rawCode, string guestId)
    {
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null || string.IsNullOrWhiteSpace(guestId))
        {
            return false;
        }

        lock (_sync)
        {
            var room = EnsureRoomLocked(code);
            return room is not null && !room.Participants.ContainsKey(guestId);
        }
    }


    /// <summary>
    /// Keeps a participant present while the native call service is publishing audio.
    /// The lease is longer than the normal stale window so a suspended WebView or a
    /// temporary network handover does not remove someone whose microphone is still live.
    /// </summary>
    public void TouchNativeMedia(string? rawCode, string guestId, string? rawName, int avatarTone, string? presenceToken = null)
    {
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null || string.IsNullOrWhiteSpace(guestId))
        {
            return;
        }

        var name = string.IsNullOrWhiteSpace(rawName) ? "Convidado" : rawName.Trim();
        var now = _time.GetUtcNow();
        var changed = false;
        var chatChanged = false;

        lock (_sync)
        {
            var room = EnsureRoomLocked(code);
            if (room is null)
            {
                return;
            }

            var leaseUntil = now.Add(NativeMediaLease);
            if (room.Participants.TryGetValue(guestId, out var participant))
            {
                participant.LastSeen = now;
                participant.LastClientSeen = now;
                participant.NativeMediaActiveUntil = leaseUntil;
                if (room.EmptySince is not null)
                {
                    room.EmptySince = null;
                    PersistEmptySinceLocked(room);
                }
                if (!string.Equals(participant.Name, name, StringComparison.Ordinal))
                {
                    participant.Name = name;
                    if (string.Equals(room.OwnerId, guestId, StringComparison.Ordinal))
                    {
                        room.OwnerName = name;
                    }
                    changed = true;
                }
            }
            else
            {
                if (room.Participants.Count >= room.MaxParticipants)
                {
                    return;
                }

                room.Participants[guestId] = new ParticipantState
                {
                    Id = guestId,
                    Name = name,
                    AvatarTone = Math.Clamp(avatarTone, 0, GuestSession.AvatarToneCount - 1),
                    JoinedAt = now,
                    LastSeen = now,
                    LastClientSeen = now,
                    NativeMediaActiveUntil = leaseUntil,
                    PresenceToken = string.IsNullOrWhiteSpace(presenceToken)
                        ? NewPresenceToken()
                        : presenceToken
                };

                if (string.Equals(room.OwnerId, guestId, StringComparison.Ordinal))
                {
                    room.OwnerName = name;
                }

                room.EmptySince = null;
                PersistEmptySinceLocked(room);
                StartVisitLocked(room, room.Participants[guestId]);
                room.LastActivityAt = now;
                chatChanged = AddSystemMessageLocked(room, $"{name} entrou na sala.");
                changed = true;
            }
        }

        if (changed)
        {
            RaiseRoomChanged(code);
            RaiseLobbyChanged();
        }

        if (chatChanged)
        {
            RaiseChatChanged(code);
        }
    }


    /// <summary>Removes ghost participants and closes rooms that became empty.</summary>
    public void PurgeStale()
    {
        var now = _time.GetUtcNow();
        var changedRooms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var chatChangedRooms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lobbyChanged = false;

        lock (_sync)
        {
            PruneRoomAccessLocked(now);

            foreach (var room in _rooms.Values.ToArray())
            {
                var expiredPunishments = room.Participants.Values
                    .Where(p => p.PunishedUntil is { } until && until <= now)
                    .ToArray();
                foreach (var participant in expiredPunishments)
                {
                    participant.PunishedUntil = null;
                    if (AddSystemMessageLocked(room, $"O castigo de {participant.Name} terminou."))
                    {
                        chatChangedRooms.Add(room.Id);
                    }
                }
                if (expiredPunishments.Length > 0)
                {
                    changedRooms.Add(room.Id);
                }

                var stale = room.Participants.Values
                    .Where(p =>
                        (p.NativeMediaActiveUntil is null || p.NativeMediaActiveUntil <= now) &&
                        (now - p.LastSeen > StaleParticipantAfter ||
                         now - p.LastClientSeen > ClientPresenceTimeout))
                    .ToArray();

                if (stale.Length == 0)
                {
                    continue;
                }

                foreach (var participant in stale)
                {
                    _logger.LogInformation(
                        "Removing stale presence for {Guest} in {Room} (seen {SeenSeconds}s ago, client {ClientSeconds}s ago).",
                        participant.Id,
                        room.Id,
                        (int)(now - participant.LastSeen).TotalSeconds,
                        (int)(now - participant.LastClientSeen).TotalSeconds);
                    room.Participants.Remove(participant.Id);
                    EndVisitLocked(room, participant.Id, now);
                }

                room.LastActivityAt = now;
                if (room.Participants.Count == 0)
                {
                    // The last user disappeared without a clean leave. Keep the
                    // complete room/history for EmptyRoomGrace, then the janitor
                    // removes it from SQLite.
                    room.EmptySince ??= now;
                }
                else if (room.EmptySince is not null)
                {
                    room.EmptySince = null;
                }

                PersistEmptySinceLocked(room);

                foreach (var participant in stale)
                {
                    if (AddSystemMessageLocked(room, $"{participant.Name} saiu por inatividade."))
                    {
                        chatChangedRooms.Add(room.Id);
                    }
                }

                if (room.Participants.Count > 0)
                {
                    changedRooms.Add(room.Id);
                }

                lobbyChanged = true;
            }

            // This also removes persisted rooms that were never loaded into memory.
            IReadOnlyList<string> expired = [];
            try
            {
                expired = _chatStore.DeleteExpiredEmptyRooms(now - EmptyRoomGrace);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not delete expired persisted rooms.");
            }

            foreach (var roomId in expired)
            {
                _rooms.Remove(roomId);
            }

            if (expired.Count > 0)
            {
                lobbyChanged = true;
            }

            var attemptCutoff = now - PasswordAttemptWindow;
            foreach (var staleCode in _passwordAttempts
                .Where(pair =>
                    pair.Value.LastFailureAt < attemptCutoff &&
                    (pair.Value.LockedUntil is null || pair.Value.LockedUntil <= now))
                .Select(pair => pair.Key)
                .ToArray())
            {
                _passwordAttempts.Remove(staleCode);
            }
        }

        foreach (var roomId in changedRooms)
        {
            RaiseRoomChanged(roomId);
        }

        foreach (var roomId in chatChangedRooms)
        {
            RaiseChatChanged(roomId);
        }

        if (lobbyChanged)
        {
            RaiseLobbyChanged();
        }
    }


    private static string NewPresenceToken() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();

}
