using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Onda.Models;

namespace Onda.Services;

public sealed partial class RoomService
{
    private sealed record PasswordSnapshot(string Salt, string Hash, bool Verified);


    private sealed class PasswordAttemptState    {
        public int Failures { get; set; }
        public DateTimeOffset LastFailureAt { get; set; }
        public DateTimeOffset? LockedUntil { get; set; }
    }


    private sealed class HandoffState
    {
        public required string RoomId { get; init; }
        public required string GuestId { get; init; }
        public required string Name { get; init; }
        public int AvatarTone { get; init; }
        public DateTimeOffset ExpiresAt { get; init; }
    }


    private sealed class RoomState
    {
        public required string Id { get; init; }
        public required string Name { get; set; }
        public required string OwnerId { get; set; }
        public required string OwnerName { get; set; }
        public DateTimeOffset CreatedAt { get; init; }
        public DateTimeOffset LastActivityAt { get; set; }
        public DateTimeOffset? EmptySince { get; set; }
        public string? PasswordSalt { get; init; }
        public string? PasswordHash { get; init; }
        public int MaxParticipants { get; set; } = 2;
        public bool HasPassword => !string.IsNullOrEmpty(PasswordHash);
        public Dictionary<string, ParticipantState> Participants { get; } = new(StringComparer.Ordinal);
        public HashSet<string> RevokedGuestIds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> HandoffBypassGuestIds { get; } = new(StringComparer.Ordinal);
    }


    private sealed class ParticipantState
    {
        public required string Id { get; init; }
        public required string Name { get; set; }
        // Secret shared with this guest only. Presence endpoints accept it as an
        // alternative to the identity cookie for clients outside the browser
        // (the Android call service).
        public string PresenceToken { get; init; } = string.Empty;
        public int AvatarTone { get; init; }
        public DateTimeOffset JoinedAt { get; init; }
        public DateTimeOffset LastSeen { get; set; }
        public DateTimeOffset LastClientSeen { get; set; }
        public DateTimeOffset LastMessageAt { get; set; }
        public DateTimeOffset ChatWindowStart { get; set; }
        public int ChatWindowCount { get; set; }
        public bool MicOn { get; set; }
        public bool CameraOn { get; set; }
        public bool ScreenOn { get; set; }
        public bool ScreenWithAudio { get; set; }
        public bool Speaking { get; set; }
        public DateTimeOffset? NativeMediaActiveUntil { get; set; }
        public string DeviceId { get; set; } = string.Empty;
        public bool MicBlocked { get; set; }
        public bool CameraBlocked { get; set; }
        public bool ScreenBlocked { get; set; }
        public bool ChatBlocked { get; set; }
        public bool ScreenAudioBlocked { get; set; }
        public DateTimeOffset? PunishedUntil { get; set; }
    }

}
