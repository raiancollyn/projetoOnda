using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Onda.Models;

namespace Onda.Services;

/// <summary>
/// Realtime room hub for lobby, presence, chat and WebRTC signaling.
/// Room metadata, visits and chat are persisted in SQLite. Only rooms currently
/// loaded for a session are kept in memory; empty rooms are removed after
/// EmptyRoomGrace.
/// </summary>
public sealed partial class RoomService
{
    public const int MaxChatMessages = RoomChatService.MaxChatMessages;
    public const int MaxStoredMessages = RoomChatService.MaxStoredMessages;
    public const int MaxRooms = 500;
    private const int MaxSignalPayloadLength = 262_144;

    /// <summary>
    /// A participant that stops reporting presence for this long is removed by
    /// the janitor. The browser sends a leave request when the page closes; this
    /// window is the backstop for crashes and network drops.
    /// </summary>
    public static TimeSpan StaleParticipantAfter => RoomPresenceService.StaleParticipantAfter;

    /// <summary>
    /// Nenhum participante sobrevive tanto tempo sem contato direto do cliente
    /// (heartbeat do navegador ou ping nativo), mesmo que o circuito do Blazor
    /// continue aberto do lado do servidor.
    /// </summary>
    public static TimeSpan ClientPresenceTimeout => RoomPresenceService.ClientPresenceTimeout;

    /// <summary>
    /// Senha lembrada por este tempo. Depois disso o convidado precisa digitar
    /// de novo, o que também mantém a tabela de autorizações pequena.
    /// </summary>
    public static TimeSpan RoomAccessLifetime => RoomPasswordService.RoomAccessLifetime;

    // The native service owns audio/video independently of the suspended WebView.
    // Keep a long lease so delayed HTTP heartbeats do not remove a live call.
    public static TimeSpan NativeMediaLease => RoomPresenceService.NativeMediaLease;

    /// <summary>
    /// A room that becomes empty is kept in SQLite for this grace window so a
    /// reload, deploy or temporary disconnection can rejoin it. The janitor
    /// deletes the room, visits and chat after this window; a join clears the
    /// empty timestamp and cancels the cleanup.
    /// </summary>
    public static readonly TimeSpan EmptyRoomGrace = TimeSpan.FromMinutes(30);

    /// <summary>Short-lived, one-time token used to move a guest identity to the desktop app.</summary>
    public static TimeSpan HandoffLifetime => RoomHandoffService.Lifetime;

    // O lifecycle é o dono do lock; os partials da fachada usam o mesmo objeto.
    private object _sync => _lifecycle.SyncRoot;
    private readonly TimeProvider _time;
    private readonly ILogger<RoomService> _logger;
    private readonly MediaOptions _media;
    private readonly StorageOptions _storage;
    private readonly ChatStore _chatStore;
    private readonly RoomPasswordService _passwords;
    private readonly RoomHandoffService _handoffs;
    private readonly RoomPresenceService _presence;
    private readonly RoomChatService _chat;
    private readonly RoomModerationService _moderation;
    private readonly RoomLifecycleService _lifecycle;

    public RoomService(
        TimeProvider time,
        ILogger<RoomService> logger,
        MediaOptions media,
        ChatStore chatStore,
        StorageOptions? storage = null,
        RoomPasswordService? passwords = null,
        RoomHandoffService? handoffs = null,
        RoomPresenceService? presence = null,
        RoomChatService? chat = null,
        RoomModerationService? moderation = null,
        RoomLifecycleService? lifecycle = null)
    {
        _time = time;
        _logger = logger;
        _media = media;
        _storage = storage ?? new StorageOptions();
        _chatStore = chatStore;
        _passwords = passwords ?? new RoomPasswordService(
            chatStore,
            time,
            NullLogger<RoomPasswordService>.Instance);
        _handoffs = handoffs ?? new RoomHandoffService(time);
        _presence = presence ?? new RoomPresenceService(time);
        _chat = chat ?? new RoomChatService(
            chatStore,
            time,
            NullLogger<RoomChatService>.Instance);
        _moderation = moderation ?? new RoomModerationService(
            chatStore,
            _chat,
            _passwords,
            time,
            NullLogger<RoomModerationService>.Instance);
        _lifecycle = lifecycle ?? new RoomLifecycleService(
            chatStore,
            _passwords,
            _presence,
            _chat,
            _moderation,
            media,
            time,
            NullLogger<RoomLifecycleService>.Instance);
    }

    public int MaxParticipantsPerRoom => _media.EffectiveMaxParticipants;


    /// <summary>Raised whenever participants, media state or participant names change.</summary>
    public event Action<string>? RoomChanged;

    /// <summary>Raised when a room's chat log receives a new message.</summary>
    public event Action<string>? ChatChanged;

    /// <summary>Raised when the public lobby summary changes (join, leave, room created/removed).</summary>
    public event Action? LobbyChanged;

    /// <summary>Raised with a routed WebRTC signaling payload.</summary>
    public event Action<RelaySignal>? SignalReceived;

    /// <summary>Reações efêmeras; não são persistidas no chat.</summary>
    public event Action<RoomReactionView>? ReactionReceived;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim>
        _attachmentGates = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _lastAttachmentPrune;
    private DateTimeOffset _lastIdentityPrune;
}
