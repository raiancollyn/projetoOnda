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

        var now = _time.GetUtcNow();
        var changed = false;
        lock (_sync)
        {
            if (_lifecycle.TryGet(code, out var room))
            {
                changed = _presence.UpdateMediaState(
                    room,
                    guestId,
                    micOn,
                    cameraOn,
                    screenOn,
                    screenWithAudio,
                    now);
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

        var now = _time.GetUtcNow();
        var changed = false;
        lock (_sync)
        {
            if (_lifecycle.TryGet(code, out var room))
            {
                changed = _presence.UpdateSpeaking(room, guestId, speaking, now);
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

        var now = _time.GetUtcNow();
        lock (_sync)
        {
            if (_lifecycle.TryGet(code, out var room))
            {
                _presence.Touch(room, guestId, now);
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

        var now = _time.GetUtcNow();
        lock (_sync)
        {
            if (_lifecycle.TryGet(code, out var room))
            {
                _presence.TouchFromClient(room, guestId, now);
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
            return _lifecycle.TryGet(code, out var room) &&
                   _presence.IsTokenValid(room, guestId, token);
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
            return room is not null && _presence.CanCreate(room, guestId);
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

            var result = _presence.TouchNative(
                room,
                guestId,
                name,
                avatarTone,
                presenceToken,
                now);
            if (result is null)
            {
                return;
            }

            if (result.EmptyCleared)
            {
                PersistEmptySinceLocked(room);
            }

            if (result.Entered)
            {
                StartVisitLocked(room, result.Participant);
                chatChanged = AddSystemMessageLocked(room, $"{name} entrou na sala.");
            }

            changed = result.Changed || result.Entered;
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

            foreach (var room in _lifecycle.Values.ToArray())
            {
                var expiredPunishments = _presence.ClearExpiredPunishments(room, now);
                foreach (var participant in expiredPunishments)
                {
                    if (AddSystemMessageLocked(room, $"O castigo de {participant.Name} terminou."))
                    {
                        chatChangedRooms.Add(room.Id);
                    }
                }
                if (expiredPunishments.Count > 0)
                {
                    changedRooms.Add(room.Id);
                }

                var stale = _presence.GetStaleParticipants(room, now);
                if (stale.Count == 0)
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
                _lifecycle.Remove(roomId);
                _chatStore.DeleteRoomAttachmentFiles(roomId);
                _attachmentGates.TryRemove(roomId, out _);
            }

            if (expired.Count > 0)
            {
                lobbyChanged = true;
            }

            _passwords.PruneFailures(now);

            if (now - _lastAttachmentPrune > TimeSpan.FromHours(6))
            {
                _lastAttachmentPrune = now;
                try
                {
                    _chatStore.PruneAttachmentStorage(now - TimeSpan.FromHours(1));
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Could not prune attachment storage.");
                }
            }

            if (_storage.GuestIdentityTtlDays > 0 &&
                now - _lastIdentityPrune > TimeSpan.FromHours(6))
            {
                _lastIdentityPrune = now;
                try
                {
                    _chatStore.DeleteGuestIdentitiesOlderThan(
                        now - TimeSpan.FromDays(_storage.GuestIdentityTtlDays));
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Could not prune old guest identities.");
                }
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
}
