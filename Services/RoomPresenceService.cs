using System.Security.Cryptography;

namespace Onda.Services;

internal sealed record NativePresenceResult(
    bool Changed,
    bool Entered,
    bool EmptyCleared,
    ParticipantState Participant);

/// <summary>
/// Regras de presença: heartbeat, token, mídia, fala e detecção de fantasmas.
/// Opera sobre o RoomState compartilhado, mas mantém a lógica fora do
/// RoomService; o lock global continua sendo aplicado pelo chamador.
/// </summary>
public sealed class RoomPresenceService
{
    public static readonly TimeSpan StaleParticipantAfter = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan ClientPresenceTimeout = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan NativeMediaLease = TimeSpan.FromMinutes(30);

    private readonly TimeProvider _time;

    public RoomPresenceService(TimeProvider time)
    {
        _time = time;
    }

    internal string NewToken() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();

    internal bool UpdateMediaState(
        RoomState room,
        string guestId,
        bool micOn,
        bool cameraOn,
        bool screenOn,
        bool screenWithAudio,
        DateTimeOffset now)
    {
        if (!room.Participants.TryGetValue(guestId, out var participant))
        {
            return false;
        }

        var punished = participant.PunishedUntil is { } until && until > now;
        micOn = micOn && !participant.MicBlocked && !punished;
        cameraOn = cameraOn && !participant.CameraBlocked && !punished;
        screenOn = screenOn && !participant.ScreenBlocked && !punished;
        screenWithAudio = screenOn && screenWithAudio && !participant.ScreenAudioBlocked;

        var changed =
            participant.MicOn != micOn ||
            participant.CameraOn != cameraOn ||
            participant.ScreenOn != screenOn ||
            participant.ScreenWithAudio != screenWithAudio;

        participant.MicOn = micOn;
        participant.CameraOn = cameraOn;
        participant.ScreenOn = screenOn;
        participant.ScreenWithAudio = screenWithAudio;
        if (!micOn)
        {
            participant.Speaking = false;
        }

        participant.LastSeen = now;
        if (participant.NativeMediaActiveUntil is not null)
        {
            participant.NativeMediaActiveUntil = now.Add(NativeMediaLease);
        }
        if (changed)
        {
            room.LastActivityAt = now;
        }

        return changed;
    }

    internal bool UpdateSpeaking(
        RoomState room,
        string guestId,
        bool speaking,
        DateTimeOffset now)
    {
        if (!room.Participants.TryGetValue(guestId, out var participant) ||
            participant.Speaking == speaking)
        {
            return false;
        }

        participant.Speaking = speaking && participant.MicOn;
        room.LastActivityAt = now;
        return true;
    }

    internal bool Touch(RoomState room, string guestId, DateTimeOffset now)
    {
        if (!room.Participants.TryGetValue(guestId, out var participant))
        {
            return false;
        }

        participant.LastSeen = now;
        return true;
    }

    internal bool TouchFromClient(RoomState room, string guestId, DateTimeOffset now)
    {
        if (!room.Participants.TryGetValue(guestId, out var participant))
        {
            return false;
        }

        participant.LastSeen = now;
        participant.LastClientSeen = now;
        return true;
    }

    internal bool IsTokenValid(RoomState room, string guestId, string? token)
    {
        if (string.IsNullOrWhiteSpace(token) ||
            !room.Participants.TryGetValue(guestId, out var participant) ||
            string.IsNullOrEmpty(participant.PresenceToken))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(participant.PresenceToken),
            System.Text.Encoding.UTF8.GetBytes(token));
    }

    internal bool CanCreate(RoomState room, string guestId) =>
        !room.Participants.ContainsKey(guestId);

    internal NativePresenceResult? TouchNative(
        RoomState room,
        string guestId,
        string name,
        int avatarTone,
        string? presenceToken,
        DateTimeOffset now)
    {
        var leaseUntil = now.Add(NativeMediaLease);
        if (room.Participants.TryGetValue(guestId, out var participant))
        {
            participant.LastSeen = now;
            participant.LastClientSeen = now;
            participant.NativeMediaActiveUntil = leaseUntil;

            var emptyCleared = room.EmptySince is not null;
            if (emptyCleared)
            {
                room.EmptySince = null;
            }

            var changed = false;
            if (!string.Equals(participant.Name, name, StringComparison.Ordinal))
            {
                participant.Name = name;
                if (string.Equals(room.OwnerId, guestId, StringComparison.Ordinal))
                {
                    room.OwnerName = name;
                }
                changed = true;
            }

            return new NativePresenceResult(changed, false, emptyCleared, participant);
        }

        if (room.Participants.Count >= room.MaxParticipants)
        {
            return null;
        }

        var created = new ParticipantState
        {
            Id = guestId,
            Name = name,
            AvatarTone = Math.Clamp(avatarTone, 0, GuestSession.AvatarToneCount - 1),
            JoinedAt = now,
            LastSeen = now,
            LastClientSeen = now,
            NativeMediaActiveUntil = leaseUntil,
            PresenceToken = string.IsNullOrWhiteSpace(presenceToken)
                ? NewToken()
                : presenceToken
        };

        room.Participants[guestId] = created;
        if (string.Equals(room.OwnerId, guestId, StringComparison.Ordinal))
        {
            room.OwnerName = name;
        }

        room.EmptySince = null;
        room.LastActivityAt = now;
        return new NativePresenceResult(true, true, true, created);
    }

    internal IReadOnlyList<ParticipantState> GetStaleParticipants(
        RoomState room,
        DateTimeOffset now) =>
        room.Participants.Values
            .Where(p =>
                (p.NativeMediaActiveUntil is null || p.NativeMediaActiveUntil <= now) &&
                (now - p.LastSeen > StaleParticipantAfter ||
                 now - p.LastClientSeen > ClientPresenceTimeout))
            .ToArray();

    internal IReadOnlyList<ParticipantState> ClearExpiredPunishments(
        RoomState room,
        DateTimeOffset now)
    {
        var expired = room.Participants.Values
            .Where(p => p.PunishedUntil is { } until && until <= now)
            .ToArray();

        foreach (var participant in expired)
        {
            participant.PunishedUntil = null;
        }

        return expired;
    }
}
