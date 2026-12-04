using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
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
    public const int MaxChatMessages = 120;
    public const int MaxStoredMessages = 2000;
    public const int MaxRooms = 500;
    private const int PasswordHashIterations = 120_000;
    private const int PasswordSaltBytes = 16;
    private const int PasswordHashBytes = 32;
    private const int MaxSignalPayloadLength = 262_144;

    /// <summary>
    /// A participant that stops reporting presence for this long is removed by
    /// the janitor. The browser sends a leave request when the page closes; this
    /// window is the backstop for crashes and network drops.
    /// </summary>
    public static readonly TimeSpan StaleParticipantAfter = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Nenhum participante sobrevive tanto tempo sem contato direto do cliente
    /// (heartbeat do navegador ou ping nativo), mesmo que o circuito do Blazor
    /// continue aberto do lado do servidor.
    /// </summary>
    public static readonly TimeSpan ClientPresenceTimeout = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Senha lembrada por este tempo. Depois disso o convidado precisa digitar
    /// de novo, o que também mantém a tabela de autorizações pequena.
    /// </summary>
    public static readonly TimeSpan RoomAccessLifetime = TimeSpan.FromDays(30);

    private static readonly TimeSpan RoomAccessPruneInterval = TimeSpan.FromHours(6);

    // The native service owns audio/video independently of the suspended WebView.
    // Keep a long lease so delayed HTTP heartbeats do not remove a live call.
    public static readonly TimeSpan NativeMediaLease = TimeSpan.FromMinutes(30);

    /// <summary>
    /// A room that becomes empty is kept in SQLite for this grace window so a
    /// reload, deploy or temporary disconnection can rejoin it. The janitor
    /// deletes the room, visits and chat after this window; a join clears the
    /// empty timestamp and cancels the cleanup.
    /// </summary>
    public static readonly TimeSpan EmptyRoomGrace = TimeSpan.FromMinutes(30);

    /// <summary>Short-lived, one-time token used to move a guest identity to the desktop app.</summary>
    public static readonly TimeSpan HandoffLifetime = TimeSpan.FromMinutes(5);

    private const string RoomCodeAlphabet = "abcdefghjkmnpqrstuvwxyz23456789";
    private const int MaxHandoffTokens = 500;
    private const int PasswordAttemptThreshold = 5;
    private const int ChatWindowSeconds = 10;
    private const int ChatWindowLimit = 12;

    private static readonly TimeSpan PasswordAttemptWindow = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan PasswordLockoutBase = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PasswordLockoutMax = TimeSpan.FromMinutes(15);

    private readonly object _sync = new();
    private readonly SemaphoreSlim _passwordSlots = new(4, 4);
    private DateTimeOffset _lastRoomAccessPrune;
    private readonly Dictionary<string, RoomState> _rooms = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HandoffState> _handoffs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PasswordAttemptState> _passwordAttempts =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, ModerationNoticeView>> _notices =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeProvider _time;
    private readonly ILogger<RoomService> _logger;
    private readonly MediaOptions _media;
    private readonly ChatStore _chatStore;

    public RoomService(
        TimeProvider time,
        ILogger<RoomService> logger,
        MediaOptions media,
        ChatStore chatStore)
    {
        _time = time;
        _logger = logger;
        _media = media;
        _chatStore = chatStore;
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
}
