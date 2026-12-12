using Onda.Models;

namespace Onda.Services;

/// <summary>
/// Estado em memória de uma sala carregada. Compartilhado pelos partials e
/// serviços internos; não é exposto fora de Onda.Services.
/// </summary>
internal sealed class RoomState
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
    public bool IsLocked { get; set; }
    public DateTimeOffset? MuteAllRequestedAt { get; set; }
    public bool HasPassword => !string.IsNullOrEmpty(PasswordHash);
    public Dictionary<string, ParticipantState> Participants { get; } = new(StringComparer.Ordinal);
    public HashSet<string> RevokedGuestIds { get; } = new(StringComparer.Ordinal);
    public HashSet<string> HandoffBypassGuestIds { get; } = new(StringComparer.Ordinal);
}

internal sealed class ParticipantState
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
    public bool HandRaised { get; set; }
    public string ConnectionQuality { get; set; } = ConnectionQualityLevels.Unknown;
    public DateTimeOffset LastReactionAt { get; set; }
    public DateTimeOffset ReactionWindowStart { get; set; }
    public int ReactionWindowCount { get; set; }
}
