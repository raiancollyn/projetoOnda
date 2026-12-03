using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using Onda.Models;
using Onda.Services;
using Onda.Components.Shared;

namespace Onda.Components.Pages;

public partial class Room
{
    private const string VoiceChannel = "voice";
    private const string ScreenChannel = "screen";

    private readonly HashSet<string> _knownPeers = new(StringComparer.Ordinal);
    private readonly List<RelaySignal> _pendingSignals = [];
    private readonly object _pendingSignalsGate = new();
    private readonly Dictionary<string, int> _voiceVolumes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _screenVolumes = new(StringComparer.Ordinal);

    [Parameter]
    public string Code { get; set; } = string.Empty;

    [SupplyParameterFromQuery(Name = "handoff")]
    public string? Handoff { get; set; }

    private RoomInfoView? _roomInfo;
    private RoomView? _room;
    private ParticipantView? _self;
    private bool _isLoading = true;
    private bool _notFound;
    private bool _joined;
    private bool _joining;
    private bool _leaveBusy;
    private bool _disposed;
    private bool _wakeLockRequested;
    private bool _sessionExpired;
    private bool _handoffUrlCleared;
    private string _companionAppUrl = string.Empty;

    private string _gatePassword = string.Empty;
    private string? _gateError;
    private bool _showGatePassword;
    private string _deviceFingerprint = string.Empty;
    private ModerationNoticeView? _moderationNotice;
    private bool _showModerationDialog;
    private bool _moderationExitStarted;
    private ParticipantView? _moderationTarget;
    private bool _showAdminDialog;
    private bool _showBansDialog;
    private bool _showRoomSettingsDialog;
    private bool _adminBusy;
    private string? _adminError;
    private string _adminKickReason = string.Empty;
    private string _adminBanReason = string.Empty;
    private string _adminPunishmentPreset = "15";
    private string _adminPunishmentCustom = "15";
    private string _adminBanPreset = "60";
    private string _adminBanCustom = "60";
    private string _adminRoomName = string.Empty;
    private int _adminRoomMax = 2;
    private IReadOnlyList<RoomBanView> _roomBans = [];
    private DateTimeOffset _moderationNow = DateTimeOffset.UtcNow;
    private CancellationTokenSource? _moderationClockCts;

    private IJSObjectReference? _jsModule;
    private DotNetObjectReference<Room>? _dotNetRef;
    private bool _jsReady;
    private bool _nativeMedia;
    private bool _presenceHeartbeatStarted;
    private string? _presenceToken;
    private bool _secondTabChecked;
    private bool _secondTabWarning;
    private string? _joinPassword;
    private bool _mediaReconnecting;
    private bool _presenceRejoinBusy;
    private bool _visibilityListenerInstalled;
    private CancellationTokenSource? _presenceLoopCts;
    private Task? _presenceLoopTask;
    private bool _jsInitializing;
    private string? _jsError;
    private bool _audioBlocked;
    private string? _actionPending;
    private bool _settingsMenuOpen;
    private bool _shareMenuOpen;
    private bool _showNotificationsDialog;
    private bool _notificationSettingsBusy;
    private bool _joinSoundEnabled = true;
    private bool _leaveSoundEnabled = true;
    private bool _messageSoundEnabled = true;
    private bool _chatNotificationsEnabled;

    private bool _localMicOn;
    private bool _hasMic;
    private bool _localCameraOn;
    private bool _showCameraDialog;
    private bool _cameraOptionsBusy;
    private IReadOnlyList<CameraDeviceView> _cameraDevices = [];
    private string _activeCameraId = "";
    private string _currentCameraId = "";
    private bool _cameraTorchSupported;
    private bool _cameraTorchOn;
    private string? _cameraOptionsError;
    private bool _localScreenOn;
    private bool _localScreenWithAudio;
    private bool _localScreenAudioEnabled;
    private bool _isFirefox;
    private bool _browserChecked;
    private bool _screenAudioWarningShown;

    private string? _focusedPeerId;
    private string? _pinnedPipPeerId;
    private bool? _mediaFit;
    private string? _volumePeerId;
    private bool _panelOpen;
    private bool _showChat;
    private int _unreadChat;
    private bool _scrollChatPending;
    private RoomChatPanel? _chatPanel;
    private string _chatDraft = string.Empty;
    private string? _chatError;
    private bool _chatSending;
    private string? _lastMessageId;
    private IReadOnlyList<ChatMessageView> _messages = [];

    private bool _showNameDialog;
    private string _nameDraft = string.Empty;
    private string? _nameError;

    private bool _showQualityDialog;
    private bool _shareHubOpen;
    private bool _showAudioRouteDialog;
    private bool _showExitDialog;
    private bool _showRefreshDialog;
    private bool _exitGuardStarted;
    private bool _audioRouteBusy;
    private bool _audioNativeMode;
    private bool _nativeRnnoiseEnabled = true;
    private bool _rnnoiseEnabled;
    private bool _audioProcessingBusy;
    private bool _audioCanSelectOutput;
    private IReadOnlyList<NativeAudioDeviceView> _audioRouteDevices = [];
    private IReadOnlyList<AudioDeviceView> _audioInputDevices = [];
    private IReadOnlyList<AudioDeviceView> _audioOutputDevices = [];
    private string _audioInputDeviceId = string.Empty;
    private string _audioOutputDeviceId = string.Empty;
    private int _audioInputVolume = 100;
    private int _audioOutputVolume = 100;
    private bool _showInstallDialog;
    private bool _installContextLoaded;
    private bool _installDesktopApp;
    private bool _installStandalone;
    private bool _installMobile;
    private ScreenShareQuality _screenQuality = ScreenShareQuality.ForPreset(ScreenShareQuality.PresetBalanced);
    private ScreenShareQuality _qualityDraft = ScreenShareQuality.ForPreset(ScreenShareQuality.PresetBalanced);
    private CameraQuality _cameraQuality = new();
    private CameraQuality _cameraQualityDraft = new();
    private bool _cameraQualityLoaded;
    private string _qualityTab = "screen";
    private TrackCapabilitiesView? _screenCapabilities;
    private TrackCapabilitiesView? _cameraCapabilities;
    private bool _capabilitiesLoading;
    private bool _isSfu;
    private bool _qualityLoaded;

    private static readonly JsonSerializerOptions QualityJsonOptions = new(JsonSerializerDefaults.Web);

    private IReadOnlyList<ParticipantView> Shares =>
        _nativeMedia && _jsModule is null
            ? []
            : _room?.Participants
                .Where(p => p.CameraOn || p.ScreenOn)
                .ToArray() ?? [];

    private IReadOnlyList<int> ScreenHeightOptions =>
        BuildHeightOptions([720, 1080, 1440, 2160], _screenCapabilities?.MaxHeight);

    private IReadOnlyList<int> ScreenFrameRateOptions =>
        BuildFrameRateOptions(_screenCapabilities?.MaxFrameRate);

    private IReadOnlyList<int> CameraHeightOptions =>
        BuildHeightOptions([480, 720, 1080, 1440, 2160], _cameraCapabilities?.MaxHeight);

    private IReadOnlyList<int> CameraFrameRateOptions =>
        BuildFrameRateOptions(_cameraCapabilities?.MaxFrameRate);

    private string ScreenCapabilitiesText
    {
        get
        {
            if (_capabilitiesLoading)
            {
                return "Detectando os limites da tela...";
            }

            if (_screenCapabilities is null)
            {
                return "Compartilhe a tela para detectar os limites reais.";
            }

            var prefix = _screenCapabilities.Estimated
                ? "Limite estimado"
                : "Tela atual";
            return $"{prefix}: {_screenCapabilities.Width}×{_screenCapabilities.Height} · até {Math.Round(_screenCapabilities.MaxFrameRate)} fps";
        }
    }

    private string CameraCapabilitiesText
    {
        get
        {
            if (_capabilitiesLoading)
            {
                return "Detectando os limites da câmera...";
            }

            if (_cameraCapabilities is null)
            {
                return "Ligue a câmera para detectar os limites reais.";
            }

            return $"Câmera: até {_cameraCapabilities.MaxWidth}×{_cameraCapabilities.MaxHeight} · {Math.Round(_cameraCapabilities.MaxFrameRate)} fps";
        }
    }

    private ParticipantView? RemoteScreenAudioPeer
    {
        get
        {
            var candidate = FocusedParticipant
                ?? (Shares.Count == 1 ? Shares[0] : null);
            return candidate is { ScreenOn: true, ScreenWithAudio: true } && candidate.Id != Guest.Id
                ? candidate
                : null;
        }
    }

    private ParticipantView? FocusedParticipant =>
        _focusedPeerId is null
            ? null
            : _room?.Participants.FirstOrDefault(p => p.Id == _focusedPeerId);

    private ParticipantView? ActiveSpeaker =>
        _room?.Participants.FirstOrDefault(p => p.Speaking);

    private ParticipantView? PinnedPipParticipant =>
        _pinnedPipPeerId is null
            ? null
            : _room?.Participants.FirstOrDefault(p => p.Id == _pinnedPipPeerId);

    private ParticipantView? PipTarget
    {
        get
        {
            var pinned = PinnedPipParticipant;
            if (pinned is not null)
            {
                return pinned;
            }

            return ActiveSpeaker is { } speaker && speaker.Id != Guest.Id
                ? speaker
                : Shares.FirstOrDefault(p => p.Id != Guest.Id)
                    ?? _room?.Participants.FirstOrDefault(p => p.Id != Guest.Id);
        }
    }

    private bool PipFollowsActiveSpeaker => _pinnedPipPeerId is null;

    private bool IsPipPinned => _pinnedPipPeerId is not null;

    private bool CanPinFocused =>
        FocusedParticipant is { } focused && focused.Id != Guest.Id;

    private bool IsFocusedPinned =>
        FocusedParticipant is { } focused && _pinnedPipPeerId == focused.Id;

    private string PipPinLabel => _pinnedPipPeerId is null
        ? "Fixar no PiP"
        : IsFocusedPinned
            ? "Soltar do PiP"
            : "Fixar esse no PiP";

    private string PipPinIcon => IsFocusedPinned ? "unlock" : "lock";

    private string PipPinTitle
    {
        get
        {
            if (!CanPinFocused)
            {
                return "Seu próprio vídeo ou tela não aparece no seu PiP.";
            }

            if (IsFocusedPinned)
            {
                return "Voltar às alternâncias do PiP";
            }

            return _pinnedPipPeerId is null
                ? "Fixar esta pessoa no PiP"
                : "Fixar este participante no lugar do fixado";
        }
    }

    private bool FocusedHasMedia =>
        FocusedParticipant is { CameraOn: true } or { ScreenOn: true };

    private IReadOnlyList<ParticipantView> OtherShares
    {
        get
        {
            var focused = FocusedParticipant;
            return focused is null ? Shares : Shares.Where(p => p.Id != focused.Id).ToArray();
        }
    }

    private bool StageHasContent => FocusedParticipant is not null || Shares.Count > 0;

    private bool ShowSpotlight => FocusedParticipant is not null;

    private string FocusedStageSubtitle
    {
        get
        {
            var focused = FocusedParticipant;
            if (focused is null)
            {
                return string.Empty;
            }

            if (focused.ScreenOn)
            {
                return $"{focused.Name} está compartilhando a tela.";
            }

            if (focused.CameraOn)
            {
                return $"{focused.Name} está com a câmera ligada.";
            }

            return focused.Speaking
                ? $"{focused.Name} está falando."
                : $"{focused.Name} está em foco.";
        }
    }

    private bool ShowCompanionAppOption =>
        !_nativeMedia &&
        _installContextLoaded &&
        !_installDesktopApp;

    private bool ShowRoomInstallButton => ShowCompanionAppOption;

    private bool ShowMobileInstallOption =>
        ShowCompanionAppOption && _installMobile;

    private bool ShowDesktopInstallOption =>
        ShowCompanionAppOption && !_installMobile;

    private bool ShowWebInstallOption =>
        ShowCompanionAppOption && !_installStandalone;

    private bool CanUseChat => _self is null || !_self.ChatBlocked;

    private bool CanUseMic =>
        _self is null || (!_self.MicBlocked && !IsPunishedNow(_self));

    private bool CanUseCamera =>
        _self is null || (!_self.CameraBlocked && !IsPunishedNow(_self));

    private bool CanUseScreen =>
        _self is null || (!_self.ScreenBlocked && !IsPunishedNow(_self));

    private bool CanUseScreenAudio =>
        _self is null || !_self.ScreenAudioBlocked;

    private bool IsPunishedNow(ParticipantView participant) =>
        participant.PunishedUntil is { } until && until > _moderationNow;

    private ParticipantView? AdminTarget =>
        _moderationTarget is null
            ? null
            : _room?.Participants.FirstOrDefault(p => p.Id == _moderationTarget.Id);

    private string QuietStageSubtitle =>
        _room is null
            ? string.Empty
            : _room.Participants.Count == 1
                ? "A sala está só sua por enquanto. Convide alguém."
                : "A conversa está rolando. Quando alguém compartilhar, aparece aqui.";

    private string RoomUrl
    {
        get
        {
            var publicUrl = Configuration["App:PublicUrl"];
            var baseUri = string.IsNullOrWhiteSpace(publicUrl) ? Nav.BaseUri : publicUrl.TrimEnd('/');
            return $"{baseUri.TrimEnd('/')}/sala/{_room?.Id ?? Code}";
        }
    }

    protected override async Task OnInitializedAsync()
    {
        Code = InputRules.NormalizeRoomCode(Code) ?? Code;
        Rooms.RoomChanged += HandleRoomChanged;
        Rooms.ChatChanged += HandleChatChanged;
        Rooms.SignalReceived += HandleSignal;

        if (!string.IsNullOrWhiteSpace(Handoff))
        {
            var handoff = Rooms.RedeemHandoffToken(Code, Handoff, Guest.Id);
            if (handoff.Success)
            {
                Guest.RestoreHandoffIdentity(handoff.Name ?? Guest.Name, handoff.AvatarTone);
                // O servidor libera a senha para este convidado (HandoffBypassGuestIds).
                Toasts.Show("Sessão transferida para o Onda Desktop.", ToastKind.Success);
            }
            else
            {
                Toasts.Show(
                    handoff.Error ?? "Não foi possível transferir a sessão.",
                    ToastKind.Error,
                    6000);
            }
        }

        _roomInfo = Rooms.GetRoomInfo(Code, Guest.Id);
        if (_roomInfo is null)
        {
            _notFound = true;
            _isLoading = false;
            return;
        }

        try
        {
            _deviceFingerprint = await JS.InvokeAsync<string>("onda.getDeviceFingerprint");
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
        {
            _deviceFingerprint = Guest.DeviceId;
        }
        if (string.IsNullOrWhiteSpace(_deviceFingerprint))
        {
            _deviceFingerprint = Guest.DeviceId;
        }

        if (Rooms.GetActiveBan(Code, _deviceFingerprint) is { } activeBan)
        {
            ShowModerationNotice(new ModerationNoticeView(
                "ban",
                activeBan.Reason,
                activeBan.ExpiresAt,
                activeBan.Permanent));
            _isLoading = false;
            return;
        }

        // Tenta entrar mesmo em sala com senha: o servidor aceita quando este
        // convidado já validou a senha atual (reentrada após restart ou F5).
        if (!_roomInfo.IsFull)
        {
            var result = Rooms.JoinRoom(
                Code,
                Guest.Id,
                Guest.AvatarTone,
                Guest.Name,
                null,
                _deviceFingerprint);
            if (result.Status == JoinRoomStatus.Success && result.Room is not null)
            {
                EnterRoom(result);
            }
            else if (result.Status == JoinRoomStatus.Banned)
            {
                ShowModerationNotice(new ModerationNoticeView(
                    "ban",
                    result.Ban?.Reason ?? result.Error,
                    result.Ban?.ExpiresAt,
                    result.Ban?.Permanent ?? true));
            }
            else if (result.Status != JoinRoomStatus.WrongPassword)
            {
                _roomInfo = Rooms.GetRoomInfo(Code, Guest.Id) ?? _roomInfo;
                _gateError = result.Error ?? "Não foi possível entrar na sala.";
            }
            else
            {
                // Senha necessária: mostra o gate sem erro na primeira visita.
                _roomInfo = Rooms.GetRoomInfo(Code, Guest.Id) ?? _roomInfo;
            }
        }

        _isLoading = false;
        await Task.CompletedTask;
    }

    private void EnterRoom(JoinRoomResult result)
    {
        if (result.Room is null)
        {
            return;
        }

        _presenceToken = result.PresenceToken ?? _presenceToken;
        PresenceWatchdog.Track(Code, Guest.Id);
        PresenceWatchdog.RestoreRequested -= HandlePresenceRestoreAsync;
        PresenceWatchdog.RestoreRequested += HandlePresenceRestoreAsync;
        _joinPassword = string.IsNullOrEmpty(_gatePassword) ? null : _gatePassword;
        ApplyRoom(result.Room, initial: true);
        _messages = result.Room.Messages;
        _lastMessageId = _messages.Count > 0 ? _messages[^1].Id : null;
        _joined = true;
        _gatePassword = string.Empty;
        _gateError = null;
        _showGatePassword = false;
        StartServerPresenceLoop();
        StartModerationClock();
    }

    private void OpenAdminDialog(ParticipantView participant)
    {
        if (_self?.IsOwner != true || participant.Id == Guest.Id)
        {
            return;
        }

        CloseRoomMenus();
        _moderationTarget = participant;
        _adminError = null;
        _adminKickReason = string.Empty;
        _adminBanReason = string.Empty;
        _adminPunishmentPreset = "15";
        _adminPunishmentCustom = "15";
        _adminBanPreset = "60";
        _adminBanCustom = "60";
        _showAdminDialog = true;
    }

    private void CloseAdminDialog()
    {
        if (_adminBusy)
        {
            return;
        }
        _showAdminDialog = false;
        _moderationTarget = null;
        _adminError = null;
    }

    private async Task ToggleAllBlocksAsync(ParticipantView target)
    {
        var allBlocked = target.MicBlocked && target.CameraBlocked &&
            target.ScreenBlocked && target.ChatBlocked && target.ScreenAudioBlocked;
        await SetBlockAsync(target, "all", !allBlocked);
    }

    private async Task SetBlockAsync(ParticipantView target, string action, bool blocked)
    {
        if (_adminBusy)
        {
            return;
        }

        _adminBusy = true;
        _adminError = null;
        try
        {
            if (!Rooms.SetBlock(Code, Guest.Id, target.Id, action, blocked, out var error))
            {
                _adminError = error;
                return;
            }

            RefreshAdminTarget();
        }
        finally
        {
            _adminBusy = false;
        }
    }

    private Task SetMicBlockAsync(ParticipantView target) =>
        SetBlockAsync(target, "mic", !target.MicBlocked);

    private Task SetCameraBlockAsync(ParticipantView target) =>
        SetBlockAsync(target, "camera", !target.CameraBlocked);

    private Task SetScreenBlockAsync(ParticipantView target) =>
        SetBlockAsync(target, "screen", !target.ScreenBlocked);

    private Task SetScreenAudioBlockAsync(ParticipantView target) =>
        SetBlockAsync(target, "screen-audio", !target.ScreenAudioBlocked);

    private Task SetChatBlockAsync(ParticipantView target) =>
        SetBlockAsync(target, "chat", !target.ChatBlocked);

    private async Task ApplyPunishmentAsync()
    {
        if (AdminTarget is not { } target || _adminBusy)
        {
            return;
        }

        if (!TryReadMinutes(_adminPunishmentPreset, _adminPunishmentCustom, 1, 10080, out var minutes))
        {
            _adminError = "Informe uma duração de castigo entre 1 minuto e 7 dias.";
            return;
        }

        _adminBusy = true;
        _adminError = null;
        try
        {
            if (!Rooms.SetPunishment(Code, Guest.Id, target.Id, minutes, remove: false, out var error))
            {
                _adminError = error;
                return;
            }
            RefreshAdminTarget();
        }
        finally
        {
            _adminBusy = false;
        }
    }

    private async Task RemovePunishmentAsync()
    {
        if (AdminTarget is not { } target || _adminBusy)
        {
            return;
        }

        _adminBusy = true;
        _adminError = null;
        try
        {
            if (!Rooms.SetPunishment(Code, Guest.Id, target.Id, null, remove: true, out var error))
            {
                _adminError = error;
                return;
            }
            RefreshAdminTarget();
        }
        finally
        {
            _adminBusy = false;
        }
    }

    private async Task KickParticipantAsync()
    {
        if (AdminTarget is not { } target || _adminBusy)
        {
            return;
        }

        _adminBusy = true;
        _adminError = null;
        try
        {
            if (!Rooms.KickParticipant(Code, Guest.Id, target.Id, _adminKickReason, out var error))
            {
                _adminError = error;
                return;
            }

            _showAdminDialog = false;
            _moderationTarget = null;
            Toasts.Show($"{target.Name} foi expulso da sala.", ToastKind.Success);
        }
        finally
        {
            _adminBusy = false;
        }
    }

    private async Task BanParticipantAsync()
    {
        if (AdminTarget is not { } target || _adminBusy)
        {
            return;
        }

        int? minutes;
        if (_adminBanPreset == "permanent")
        {
            minutes = null;
        }
        else if (!TryReadMinutes(_adminBanPreset, _adminBanCustom, 1, 525600, out var parsed))
        {
            _adminError = "Informe uma duração de banimento válida.";
            return;
        }
        else
        {
            minutes = parsed;
        }

        _adminBusy = true;
        _adminError = null;
        try
        {
            if (!Rooms.BanParticipant(
                    Code,
                    Guest.Id,
                    target.Id,
                    _adminBanReason,
                    minutes,
                    out _,
                    out var error))
            {
                _adminError = error;
                return;
            }

            _showAdminDialog = false;
            _moderationTarget = null;
            Toasts.Show($"{target.Name} foi banido da sala.", ToastKind.Success);
        }
        finally
        {
            _adminBusy = false;
        }
    }

    private async Task TransferOwnershipAsync()
    {
        if (AdminTarget is not { } target || _adminBusy)
        {
            return;
        }

        _adminBusy = true;
        _adminError = null;
        try
        {
            if (!Rooms.TransferOwnership(Code, Guest.Id, target.Id, out var error))
            {
                _adminError = error;
                return;
            }

            _showAdminDialog = false;
            _moderationTarget = null;
            Toasts.Show($"A administração agora é de {target.Name}.", ToastKind.Success);
        }
        finally
        {
            _adminBusy = false;
        }
    }

    private void RefreshAdminTarget()
    {
        var id = _moderationTarget?.Id;
        _moderationTarget = id is null
            ? null
            : _room?.Participants.FirstOrDefault(p => p.Id == id);
        if (_moderationTarget is null)
        {
            _showAdminDialog = false;
        }
    }

    private static bool TryReadMinutes(
        string? preset,
        string? custom,
        int min,
        int max,
        out int minutes)
    {
        minutes = 0;
        if (string.Equals(preset, "custom", StringComparison.Ordinal))
        {
            return int.TryParse(custom, out minutes) && minutes >= min && minutes <= max;
        }
        return int.TryParse(preset, out minutes) && minutes >= min && minutes <= max;
    }

    private async Task OpenBansFromMenu()
    {
        CloseRoomMenus();
        _adminError = null;
        _showBansDialog = true;
        _roomBans = Rooms.GetBans(Code, Guest.Id);
        await InvokeAsync(StateHasChanged);
    }

    private Task CloseBansDialogAsync()
    {
        _showBansDialog = false;
        _adminError = null;
        return Task.CompletedTask;
    }

    private async Task RemoveBanAsync(string banId)
    {
        if (_adminBusy)
        {
            return;
        }

        _adminBusy = true;
        _adminError = null;
        try
        {
            if (!Rooms.RemoveBan(Code, Guest.Id, banId, out var error))
            {
                _adminError = error;
                return;
            }
            _roomBans = Rooms.GetBans(Code, Guest.Id);
        }
        finally
        {
            _adminBusy = false;
        }
    }

    private void OpenRoomSettingsFromMenu()
    {
        if (_self?.IsOwner != true)
        {
            return;
        }

        CloseRoomMenus();
        _adminError = null;
        _adminRoomName = _room?.Name ?? string.Empty;
        _adminRoomMax = _room?.MaxParticipants ?? MediaSettings.EffectiveMaxParticipants;
        _showRoomSettingsDialog = true;
    }

    private void CloseRoomSettingsDialog()
    {
        if (_adminBusy)
        {
            return;
        }
        _showRoomSettingsDialog = false;
        _adminError = null;
    }

    private async Task SaveRoomSettingsAsync()
    {
        if (_adminBusy)
        {
            return;
        }

        _adminBusy = true;
        _adminError = null;
        try
        {
            if (!Rooms.UpdateRoomSettings(
                    Code,
                    Guest.Id,
                    _adminRoomName,
                    _adminRoomMax,
                    out var error))
            {
                _adminError = error;
                return;
            }

            _showRoomSettingsDialog = false;
            Toasts.Show("Configurações da sala atualizadas.", ToastKind.Success);
        }
        finally
        {
            _adminBusy = false;
        }
    }

    private string PunishmentRemaining(DateTimeOffset? until)
    {
        if (until is null)
        {
            return "0:00";
        }

        var remaining = until.Value - _moderationNow;
        if (remaining <= TimeSpan.Zero)
        {
            return "0:00";
        }
        if (remaining.TotalHours >= 1)
        {
            return $"{(int)remaining.TotalHours}:{remaining.Minutes:00}:{remaining.Seconds:00}";
        }
        return $"{remaining.Minutes}:{remaining.Seconds:00}";
    }

    private static string BanDurationLabel(DateTimeOffset? expiresAt, bool permanent)
    {
        if (permanent || expiresAt is null)
        {
            return "Permanente";
        }

        var remaining = expiresAt.Value - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            return "Expirado";
        }
        if (remaining.TotalDays >= 1)
        {
            return $"{(int)remaining.TotalDays} dia(s) restante(s)";
        }
        if (remaining.TotalHours >= 1)
        {
            return $"{(int)remaining.TotalHours} hora(s) restante(s)";
        }
        return $"{Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes))} minuto(s) restante(s)";
    }

    private string ParticipantStatusIcon(ParticipantView person)
    {
        if (IsPunishedNow(person))
        {
            return "clock";
        }
        if (person.MicBlocked)
        {
            return "mic-off";
        }
        if (person.ChatBlocked)
        {
            return "chat";
        }
        return person.MicOn ? "mic" : "mic-off";
    }

    private string ParticipantStatusText(ParticipantView person)
    {
        if (IsPunishedNow(person))
        {
            return $"De castigo · {PunishmentRemaining(person.PunishedUntil)}";
        }
        if (person.MicBlocked)
        {
            return "Microfone bloqueado";
        }
        if (person.ChatBlocked)
        {
            return "Chat bloqueado";
        }
        return person.Speaking
            ? "Falando agora"
            : person.MicOn ? "Microfone ligado" : "Silenciado";
    }

    private void ShowModerationNotice(ModerationNoticeView notice)
    {
        _moderationNotice = notice;
        _showModerationDialog = true;
        _joined = false;
        StopServerPresenceLoop();
        _moderationClockCts?.Cancel();
        _ = DisableRoomExitGuardAsync();
        _ = StopModeratedSessionAsync();
    }

    private bool TryShowModerationNotice()
    {
        if (_moderationNotice is not null)
        {
            return true;
        }

        var notice = Rooms.TakeNotice(Code, Guest.Id);
        if (notice is null)
        {
            return false;
        }

        ShowModerationNotice(notice);
        return true;
    }

    private async Task StopModeratedSessionAsync()
    {
        try
        {
            await StopPresenceHeartbeatAsync();
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
        }

        try
        {
            await StopNativeCallAsync();
        }
        catch
        {
            // A chamada nativa pode não estar ativa.
        }

        if (_jsModule is not null)
        {
            try
            {
                await _jsModule.InvokeVoidAsync("disposeRoom");
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException or ObjectDisposedException)
            {
            }
        }
    }

    private async Task FinishModerationExitAsync()
    {
        if (_moderationExitStarted)
        {
            return;
        }
        _moderationExitStarted = true;
        await DisableRoomExitGuardAsync();
        _showModerationDialog = false;
        await InvokeAsync(() => Nav.NavigateTo("/", forceLoad: true));
    }

    private async Task ApplySelfModerationAsync()
    {
        if (_self is null)
        {
            return;
        }

        try
        {
            if (_localMicOn && !CanUseMic)
            {
                if (_nativeMedia)
                {
                    await JS.InvokeVoidAsync("onda.setNativeMic", false);
                    await OnLocalMediaStateChanged(false, true, _localCameraOn, _localScreenOn, _localScreenWithAudio);
                }
                else if (_jsModule is not null)
                {
                    await _jsModule.InvokeVoidAsync("toggleMicrophone");
                }
            }

            if (_localCameraOn && !CanUseCamera)
            {
                if (_nativeMedia)
                {
                    await JS.InvokeAsync<bool>("onda.setNativeCamera", false);
                    await OnLocalMediaStateChanged(_localMicOn, true, false, _localScreenOn, _localScreenWithAudio);
                }
                else if (_jsModule is not null)
                {
                    await _jsModule.InvokeVoidAsync("toggleCamera");
                }
            }

            if (_localScreenOn && !CanUseScreen)
            {
                if (_nativeMedia)
                {
                    await JS.InvokeVoidAsync("onda.stopNativeScreenShare");
                    await OnLocalMediaStateChanged(_localMicOn, true, _localCameraOn, false, false);
                }
                else if (_jsModule is not null)
                {
                    await _jsModule.InvokeVoidAsync("toggleScreenShare");
                }
            }

            if (_localScreenWithAudio && !CanUseScreenAudio && _jsModule is not null)
            {
                var muted = await _jsModule.InvokeAsync<bool>("setScreenAudioEnabled", false);
                if (muted)
                {
                    _localScreenAudioEnabled = false;
                    await InvokeAsync(StateHasChanged);
                }
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            // O snapshot e o servidor continuam bloqueando a ação.
        }
    }

    private void StartModerationClock()    {
        _moderationClockCts?.Cancel();
        var cts = new CancellationTokenSource();
        _moderationClockCts = cts;
        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            try
            {
                while (await timer.WaitForNextTickAsync(cts.Token))
                {
                    if (_disposed)
                    {
                        return;
                    }

                    await InvokeAsync(() =>
                    {
                        _moderationNow = DateTimeOffset.UtcNow;
                        if (_room?.Participants.Any(p => p.IsPunished) == true)
                        {
                            StateHasChanged();
                        }
                    });
                }
            }
            catch (OperationCanceledException)
            {
                // Page disposed.
            }
        });
    }

    private void StartServerPresenceLoop()
    {
        if (_presenceLoopTask is { IsCompleted: false })
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _presenceLoopCts = cts;
        Rooms.Touch(Code, Guest.Id);
        _presenceLoopTask = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
            try
            {
                while (await timer.WaitForNextTickAsync(cts.Token))
                {
                    if (_disposed || !_joined)
                    {
                        break;
                    }

                    Rooms.Touch(Code, Guest.Id);
                }
            }
            catch (OperationCanceledException)
            {
                // The room page is going away.
            }
        });
    }

    private void StopServerPresenceLoop()
    {
        var cts = _presenceLoopCts;
        _presenceLoopCts = null;
        _presenceLoopTask = null;
        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already stopped.
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender && _mediaFit is null)
        {
            try
            {
                var savedFit = await JS.InvokeAsync<string?>("onda.getMediaFit");
                if (savedFit is "contain" or "cover")
                {
                    _mediaFit = savedFit == "contain";
                    StateHasChanged();
                }
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
            {
                // No saved preference; keep the per-content default.
            }
        }

        if (!_handoffUrlCleared && !string.IsNullOrWhiteSpace(Handoff))
        {
            _handoffUrlCleared = true;
            try
            {
                await JS.InvokeVoidAsync("history.replaceState", null, "", $"/sala/{Code}");
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                // The URL is cosmetic; the token is already single-use.
            }
        }

        if (_joined && !_presenceHeartbeatStarted)
        {
            _presenceHeartbeatStarted = true;
            try
            {
                await JS.InvokeVoidAsync("onda.startPresenceHeartbeat", Code, Guest.Id, _presenceToken);
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                // Native mode still sends its own heartbeat.
            }
        }

        if (_joined && !_visibilityListenerInstalled)
        {
            _visibilityListenerInstalled = true;
            try
            {
                _dotNetRef ??= DotNetObjectReference.Create(this);
                await JS.InvokeVoidAsync("onda.registerVisibilityListener", _dotNetRef);
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                _visibilityListenerInstalled = false;
            }
        }

        if (_joined && !_exitGuardStarted)
        {
            _exitGuardStarted = true;
            try
            {
                _dotNetRef ??= DotNetObjectReference.Create(this);
                await JS.InvokeVoidAsync("onda.registerExitGuard", _dotNetRef);
                await JS.InvokeVoidAsync("onda.setRoomExitGuard", true);
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                _exitGuardStarted = false;
            }
        }

        if (_disposed || !_joined)
        {
            if (_scrollChatPending)
            {
                await ScrollChatAsync();
            }

            return;
        }

        if (!_wakeLockRequested)
        {
            _wakeLockRequested = true;
            try
            {
                await JS.InvokeVoidAsync("onda.setWakeLock", true);
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                // A tela pode continuar apagando em navegadores sem Wake Lock.
            }
        }

        if (!_browserChecked)
        {
            _browserChecked = true;
            try
            {
                _isFirefox = await JS.InvokeAsync<bool>("onda.isFirefox");
                StateHasChanged();
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                // A página continua funcionando mesmo sem a detecção do navegador.
            }
        }

        if (!_installContextLoaded)
        {
            await LoadInstallContextAsync();
        }

        if (!_jsReady && !_jsInitializing && _jsError is null)
        {
            await InitializeInteropAsync();
        }

        if (_jsReady)
        {
            await ReconcilePeersAsync();
            await SyncMediaElementsAsync();
        }

        if (_joined && !_secondTabChecked && _jsReady)
        {
            _secondTabChecked = true;
            try
            {
                _secondTabWarning = await JS.InvokeAsync<bool>("onda.registerRoomTab", Code);
                if (_secondTabWarning)
                {
                    StateHasChanged();
                }
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
            {
                // O aviso de segunda aba é opcional.
            }
        }

        if (_scrollChatPending)
        {
            await ScrollChatAsync();
        }
    }

    private async Task InitializeInteropAsync()
    {
        _jsInitializing = true;
        try
        {
            if (!_qualityLoaded)
            {
                _screenQuality = await LoadScreenQualityAsync();
                _qualityDraft = _screenQuality.Clone();
                _qualityLoaded = true;
            }

            if (!_cameraQualityLoaded)
            {
                _cameraQuality = await LoadCameraQualityAsync();
                _cameraQualityDraft = _cameraQuality.Clone();
                _cameraQualityLoaded = true;
            }

            var useLiveKit = MediaSettings.EffectiveProvider == MediaOptions.LiveKitProvider;
            string? livekitUrl = null;
            string? livekitToken = null;
            string? viewerToken = null;

            if (useLiveKit)
            {
                try
                {
                    livekitUrl = MediaSettings.LiveKit.Url;
                    livekitToken = LiveKitTokens.CreateRoomToken(Code, Guest.Id, Guest.Name);
                    viewerToken = LiveKitTokens.CreateRoomToken(
                        Code,
                        $"{Guest.Id}-viewer",
                        $"{Guest.Name} (vídeo)");
                    _isSfu = true;
                }
                catch (Exception)
                {
                    _isSfu = false;
                    useLiveKit = false;
                    Toasts.Show(
                        "O servidor de mídia SFU não está disponível. A sala continuará no modo P2P.",
                        ToastKind.Error,
                        7000);
                }
            }
            else
            {
                _isSfu = false;
            }

            var configuration = new
            {
                provider = useLiveKit ? "livekit" : "mesh",
                livekitUrl,
                livekitToken,
                selfName = Guest.Name,
                iceServers = MediaSettings.IceServers
                    .Select(server => new
                    {
                        urls = server.Urls,
                        username = server.Username,
                        credential = server.Credential
                    })
                    .ToArray(),
                quality = ToJsQuality(_screenQuality),
                cameraQuality = ToJsCameraQuality(_cameraQuality),
                presenceToken = _presenceToken
            };

            var nativeMobile = false;
            if (useLiveKit &&
                !string.IsNullOrWhiteSpace(livekitUrl) &&
                !string.IsNullOrWhiteSpace(livekitToken))
            {
                try
                {
                    nativeMobile = await JS.InvokeAsync<bool>("onda.isNativeMobile");
                }
                catch (Exception ex) when (ex is JSException or JSDisconnectedException)
                {
                    nativeMobile = false;
                }
            }

            if (nativeMobile && livekitUrl is not null && livekitToken is not null)
            {
                try
                {
                    _dotNetRef ??= DotNetObjectReference.Create(this);
                    await JS.InvokeVoidAsync("onda.registerNativeMicListener", _dotNetRef);
                    await JS.InvokeVoidAsync(
                        "onda.startNativeCall",
                        livekitUrl,
                        livekitToken,
                        Code,
                        Guest.Id,
                        Nav.BaseUri,
                        Guest.Name,
                        Guest.AvatarTone,
                        ToJsCameraQuality(_cameraQuality),
                        _presenceToken);
                    _nativeMedia = true;
                    PresenceWatchdog.SetPreserve(true);
                    _jsReady = true;
                    _ = ApplySelfModerationAsync();

                    if (viewerToken is not null &&
                        !string.IsNullOrWhiteSpace(livekitUrl))
                    {
                        try
                        {
                            var viewerConfiguration = new
                            {
                                provider = "livekit",
                                livekitUrl,
                                livekitToken = viewerToken,
                                selfName = Guest.Name,
                                viewerMode = true,
                                iceServers = configuration.iceServers,
                                quality = configuration.quality,
                                cameraQuality = configuration.cameraQuality
                            };
                            var viewerModulePath = new Uri(
                                new Uri(Nav.BaseUri),
                                "js/livekit-room.js").AbsolutePath;
                            _jsModule = await JS.InvokeAsync<IJSObjectReference>(
                                "import",
                                viewerModulePath);
                            var viewerReady = await _jsModule.InvokeAsync<bool>(
                                "initialize",
                                _dotNetRef,
                                Code,
                                $"{Guest.Id}-viewer",
                                viewerConfiguration);
                            if (!viewerReady)
                            {
                                _jsModule = null;
                            }
                        }
                        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
                        {
                            _jsModule = null;
                        }
                    }

                    var nativeMicOn = true;
                    var nativeCameraOn = false;
                    var nativeScreenOn = false;
                    try
                    {
                        nativeMicOn = await JS.InvokeAsync<bool>("onda.getNativeMic");
                        nativeCameraOn = await JS.InvokeAsync<bool>("onda.getNativeCamera");
                        nativeScreenOn = await JS.InvokeAsync<bool>("onda.getNativeScreenShare");
                        _nativeRnnoiseEnabled = await JS.InvokeAsync<bool>("onda.getNativeRnnoise");
                    }
                    catch (Exception ex) when (ex is JSException or JSDisconnectedException)
                    {
                        // Keep conservative defaults if the native bridge is still starting.
                    }

                    await OnLocalMediaStateChanged(nativeMicOn, true, nativeCameraOn, nativeScreenOn, false);
                    return;
                }
                catch (Exception ex) when (ex is JSException or JSDisconnectedException)
                {
                    _nativeMedia = false;
                    PresenceWatchdog.SetPreserve(false);
                    Toasts.Show(
                        "Não foi possível iniciar a chamada nativa. Continuando pelo navegador.",
                        ToastKind.Error,
                        7000);
                }
            }

            var moduleFile = useLiveKit ? "livekit-room.js" : "webrtc.js";
            var modulePath = new Uri(new Uri(Nav.BaseUri), $"js/{moduleFile}").AbsolutePath;
            _jsModule = await JS.InvokeAsync<IJSObjectReference>("import", modulePath);
            _dotNetRef = DotNetObjectReference.Create(this);
            await _jsModule.InvokeVoidAsync("initialize", _dotNetRef, Code, Guest.Id, configuration);
            _jsReady = true;
            await PushInitialVolumesAsync();
            await FlushPendingSignalsAsync();
            _ = ApplySelfModerationAsync();
        }
        catch (Exception ex) when (ex is JSException or InvalidOperationException or JSDisconnectedException)
        {
            _jsError = "Não conseguimos iniciar o áudio e o vídeo neste navegador.";
            Toasts.Show(_jsError, ToastKind.Error, 6500);
        }
        finally
        {
            _jsInitializing = false;
        }
    }

    private async Task<ScreenShareQuality> LoadScreenQualityAsync()
    {
        try
        {
            var json = await JS.InvokeAsync<string>("onda.readScreenQuality");
            if (!string.IsNullOrWhiteSpace(json))
            {
                var loaded = JsonSerializer.Deserialize<ScreenShareQuality>(json, QualityJsonOptions);
                if (loaded is not null)
                {
                    return loaded.Normalize();
                }
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or JsonException)
        {
            // Preferences are optional.
        }

        return ScreenShareQuality.ForPreset(ScreenShareQuality.PresetBalanced);
    }

    private async Task<CameraQuality> LoadCameraQualityAsync()
    {
        try
        {
            var json = await JS.InvokeAsync<string>("onda.readCameraQuality");
            if (!string.IsNullOrWhiteSpace(json))
            {
                var loaded = JsonSerializer.Deserialize<CameraQuality>(json, QualityJsonOptions);
                if (loaded is not null)
                {
                    return loaded.Normalize();
                }
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or JsonException)
        {
            // Preferences are optional.
        }

        return new CameraQuality().Normalize();
    }

    private object ToJsQuality(ScreenShareQuality quality) => new
    {
        preset = quality.Preset,
        height = quality.Height,
        width = quality.Width,
        frameRate = quality.FrameRate,
        bitrateKbps = quality.BitrateKbps,
        codec = quality.Codec,
        contentMode = quality.ContentMode
    };

    private object ToJsCameraQuality(CameraQuality quality) => new
    {
        height = quality.Height,
        width = quality.Width,
        frameRate = quality.FrameRate,
        bitrateKbps = quality.BitrateKbps
    };

    private static IReadOnlyList<int> BuildHeightOptions(
        IReadOnlyList<int> defaults,
        double? maxHeight)
    {
        var options = defaults
            .Where(height => !maxHeight.HasValue || height <= Math.Max(480, maxHeight.Value))
            .ToList();

        if (options.Count == 0)
        {
            options.Add(defaults[0]);
        }

        return options;
    }

    private static IReadOnlyList<int> BuildFrameRateOptions(double? maxFrameRate)
    {
        var limit = maxFrameRate.HasValue ? Math.Max(15, Math.Floor(maxFrameRate.Value)) : 60;
        var options = new List<int> { 15, 24, 30, 60 }
            .Where(frameRate => frameRate <= limit)
            .ToList();

        var detected = (int)limit;
        if (detected >= 15 && !options.Contains(detected))
        {
            options.Add(detected);
            options.Sort();
        }

        if (options.Count == 0)
        {
            options.Add(15);
        }

        return options;
    }

    private static int ClampHeight(int value, IReadOnlyList<int> options, int fallback)
    {
        if (options.Contains(value))
        {
            return value;
        }

        return options.LastOrDefault() > 0 ? options.Last() : fallback;
    }

    private static int ClampFrameRate(int value, IReadOnlyList<int> options, int fallback)
    {
        if (options.Contains(value))
        {
            return value;
        }

        return options.LastOrDefault() > 0 ? options.Last() : fallback;
    }

    private async Task ReconcilePeersAsync()
    {
        if (_jsModule is null || _room is null)
        {
            return;
        }

        if (_isSfu)
        {
            // LiveKit owns the SFU subscriptions; there is no peer-by-peer
            // mesh to reconcile in this mode.
            return;
        }

        var currentPeerIds = _room.Participants
            .Where(p => p.Id != Guest.Id)
            .Select(p => p.Id)
            .ToHashSet(StringComparer.Ordinal);

        var departed = _knownPeers.Where(id => !currentPeerIds.Contains(id)).ToArray();
        foreach (var peerId in departed)
        {
            _knownPeers.Remove(peerId);
            _voiceVolumes.Remove(peerId);
            _screenVolumes.Remove(peerId);
            if (_volumePeerId == peerId)
            {
                _volumePeerId = null;
            }

            try
            {
                await _jsModule.InvokeVoidAsync("disconnectPeer", peerId);
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                // Connection may already be closed by the browser.
            }
        }

        foreach (var peerId in currentPeerIds.Where(id => !_knownPeers.Contains(id)))
        {
            _knownPeers.Add(peerId);
            _voiceVolumes.TryAdd(peerId, 80);
            _screenVolumes.TryAdd(peerId, 80);
            try
            {
                await _jsModule.InvokeVoidAsync("connectPeer", peerId);
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                _knownPeers.Remove(peerId);
                Toasts.Show("Não foi possível iniciar a transmissão com uma pessoa da sala.", ToastKind.Error);
            }
        }
    }

    private async Task SyncMediaElementsAsync()
    {
        if (_jsModule is null)
        {
            return;
        }

        try
        {
            await _jsModule.InvokeVoidAsync("syncMediaElements");
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            // The page is probably navigating away.
        }
    }

    private async Task FlushPendingSignalsAsync()
    {
        if (!_jsReady || _jsModule is null)
        {
            return;
        }

        RelaySignal[] pending;
        lock (_pendingSignalsGate)
        {
            pending = _pendingSignals.ToArray();
            _pendingSignals.Clear();
        }

        foreach (var signal in pending)
        {
            try
            {
                await _jsModule.InvokeVoidAsync("receiveSignal", signal.FromId, signal.Payload);
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                break;
            }
        }
    }

    private void HandleRoomChanged(string roomId)
    {
        if (_disposed || !string.Equals(roomId, Code, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _ = InvokeAsync(() =>
        {
            if (_disposed)
            {
                return;
            }

            if (!_joined)
            {
                var info = Rooms.GetRoomInfo(Code, Guest.Id);
                if (info is null)
                {
                    _notFound = true;
                    _roomInfo = null;
                }
                else
                {
                    _roomInfo = info;
                }

                StateHasChanged();
                return;
            }

            var snapshot = Rooms.GetSnapshot(Code);
            if (snapshot is null)
            {
                _notFound = true;
                _joined = false;
                StateHasChanged();
                return;
            }

            ApplyRoom(snapshot, initial: false);
            StateHasChanged();
        });
    }

    private void HandleSignal(RelaySignal signal)
    {
        if (_disposed ||
            !string.Equals(signal.RoomId, Code, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(signal.ToId, Guest.Id, StringComparison.Ordinal))
        {
            return;
        }

        if (!_jsReady)
        {
            lock (_pendingSignalsGate)
            {
                if (_pendingSignals.Count < 128)
                {
                    _pendingSignals.Add(signal);
                }
            }

            return;
        }

        _ = InvokeAsync(async () =>
        {
            if (_disposed || _jsModule is null)
            {
                return;
            }

            try
            {
                await _jsModule.InvokeVoidAsync("receiveSignal", signal.FromId, signal.Payload);
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                // A peer may have left while its final candidates were in flight.
            }
        });
    }

    private void ApplyRoom(RoomView room, bool initial)
    {
        var previousIds = initial || _room is null
            ? null
            : _room.Participants.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);

        _room = room;
        _self = room.Participants.FirstOrDefault(p => p.Id == Guest.Id);

        if (_self?.IsOwner != true)
        {
            _showAdminDialog = false;
            _showBansDialog = false;
            _showRoomSettingsDialog = false;
            _moderationTarget = null;
        }
        else if (_moderationTarget is not null &&
                 room.Participants.All(p => p.Id != _moderationTarget.Id))
        {
            _showAdminDialog = false;
            _moderationTarget = null;
        }

        foreach (var participant in room.Participants)
        {
            _voiceVolumes.TryAdd(participant.Id, 80);
            _screenVolumes.TryAdd(participant.Id, 80);
        }

        var pipFocusChanged = false;

        if (_pinnedPipPeerId is not null &&
            room.Participants.All(p => p.Id != _pinnedPipPeerId))
        {
            _pinnedPipPeerId = null;
            pipFocusChanged = true;
        }

        if (_focusedPeerId is not null &&
            room.Participants.All(p => p.Id != _focusedPeerId))
        {
            _focusedPeerId = null;
            _pinnedPipPeerId = null;
            pipFocusChanged = true;
        }

        if (pipFocusChanged)
        {
            _ = UpdatePipFocusAsync();
        }

        if (_volumePeerId is not null && room.Participants.All(p => p.Id != _volumePeerId))
        {
            _volumePeerId = null;
        }

        if (initial)
        {
            _unreadChat = 0;
            return;
        }

        if (previousIds is not null)
        {
            var currentIds = room.Participants.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
            if (currentIds.Except(previousIds).Any(id => id != Guest.Id))
            {
                PlayRoomSound("join");
            }

            if (previousIds.Except(currentIds).Any(id => id != Guest.Id))
            {
                PlayRoomSound("leave");
            }
        }

        if (_self is null)
        {
            if (TryShowModerationNotice())
            {
                return;
            }

            TryRestorePresence();
            return;
        }

        _ = ApplySelfModerationAsync();
    }

    private void TryRestorePresence()
    {
        if (_disposed || _presenceRejoinBusy)
        {
            return;
        }

        _presenceRejoinBusy = true;
        _ = InvokeAsync(async () =>
        {
            try
            {
                var result = Rooms.JoinRoom(Code, Guest.Id, Guest.AvatarTone, Guest.Name, _gatePassword, _deviceFingerprint);
                if (result.Status == JoinRoomStatus.Banned)
                {
                    ShowModerationNotice(new ModerationNoticeView(
                        "ban",
                        result.Ban?.Reason ?? result.Error,
                        result.Ban?.ExpiresAt,
                        result.Ban?.Permanent ?? true));
                    return;
                }
                if (result.Status == JoinRoomStatus.Success && result.Room is not null)
                {
                    _room = result.Room;
                    _presenceToken = result.PresenceToken ?? _presenceToken;
                    PresenceWatchdog.Track(Code, Guest.Id);
                    _self = result.Room.Participants.FirstOrDefault(p => p.Id == Guest.Id);
                    if (_self is not null)
                    {
                        _sessionExpired = false;
                        try
                        {
                            await JS.InvokeVoidAsync("onda.startPresenceHeartbeat", Code, Guest.Id, _presenceToken);
                        }
                        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
                        {
                            // Native mode already has its own heartbeat.
                        }

                        StateHasChanged();
                    }
                    else
                    {
                        _sessionExpired = true;
                        _ = DisableRoomExitGuardAsync();
                    }
                }
                else
                {
                    _sessionExpired = true;
                    _ = DisableRoomExitGuardAsync();
                }
            }
            catch
            {
                _sessionExpired = true;
                _ = DisableRoomExitGuardAsync();
            }
            finally
            {
                _presenceRejoinBusy = false;
            }
        });
    }

    private void HandleChatChanged(string roomId)
    {
        if (_disposed || !_joined || !string.Equals(roomId, Code, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _ = InvokeAsync(() =>
        {
            if (_disposed || !_joined || _room is null)
            {
                return;
            }

            ApplyChatMessages(Rooms.GetChatMessages(Code));
            StateHasChanged();
        });
    }

    private void ApplyChatMessages(IReadOnlyList<ChatMessageView> messages)
    {
        var hadCursor = !string.IsNullOrEmpty(_lastMessageId);
        var newMessages = new List<ChatMessageView>();
        if (messages.Count > 0)
        {
            var previousIndex = string.IsNullOrEmpty(_lastMessageId)
                ? -2
                : FindMessageIndex(messages, _lastMessageId);

            if (previousIndex >= 0)
            {
                newMessages.AddRange(messages.Skip(previousIndex + 1));
            }
            else if (previousIndex == -2)
            {
                newMessages.AddRange(messages);
            }
            else
            {
                newMessages.AddRange(messages);
            }
        }

        _messages = messages;
        _lastMessageId = messages.Count > 0 ? messages[^1].Id : null;

        if (_room is null || _self is null)
        {
            return;
        }

        var unreadCandidates = newMessages
            .Where(m => !m.IsSystem && m.SenderId != Guest.Id)
            .Count();

        if (hadCursor)
        {
            var incoming = newMessages
                .Where(m => !m.IsSystem && m.SenderId != Guest.Id)
                .ToArray();
            if (incoming.Length > 0)
            {
                PlayRoomSound("message");
                foreach (var message in incoming.TakeLast(5))
                {
                    NotifyChat(message);
                }
            }
        }

        if (unreadCandidates > 0)
        {
            if (_showChat)
            {
                _scrollChatPending = true;
            }
            else
            {
                _unreadChat += unreadCandidates;
            }
        }
        else if (newMessages.Count > 0 && _showChat)
        {
            _scrollChatPending = true;
        }
    }

    private static int FindMessageIndex(IReadOnlyList<ChatMessageView> messages, string messageId)
    {
        for (var i = 0; i < messages.Count; i++)
        {
            if (messages[i].Id == messageId)
            {
                return i;
            }
        }

        return -1;
    }

    [JSInvokable]
    public Task OnWebRtcSignal(string targetId, string payload)
    {
        if (!_disposed && _joined && !string.IsNullOrWhiteSpace(targetId) && targetId != Guest.Id)
        {
            Rooms.RelaySignal(Code, Guest.Id, targetId, payload);
        }

        return Task.CompletedTask;
    }

    [JSInvokable]
    public Task OnPageVisible()
    {
        if (_disposed || !_joined)
        {
            return Task.CompletedTask;
        }

        if (_self is null)
        {
            TryRestorePresence();
            return Task.CompletedTask;
        }

        _presenceHeartbeatStarted = true;
        _ = InvokeAsync(async () =>
        {
            try
            {
                await JS.InvokeVoidAsync("onda.startPresenceHeartbeat", Code, Guest.Id, _presenceToken);
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                // Native mode still sends its own heartbeat.
            }
        });
        return Task.CompletedTask;
    }

    [JSInvokable]
    public Task OnNativeMicChanged(bool enabled)    {
        if (_disposed || !_nativeMedia)
        {
            return Task.CompletedTask;
        }

        return OnLocalMediaStateChanged(enabled, true, _localCameraOn, _localScreenOn, false);
    }

    [JSInvokable]
    public Task OnNativeCameraChanged(bool enabled)
    {
        if (_disposed || !_nativeMedia)
        {
            return Task.CompletedTask;
        }

        return OnLocalMediaStateChanged(_localMicOn, true, enabled, _localScreenOn, false);
    }

    [JSInvokable]
    public Task OnNativeScreenChanged(bool enabled)
    {
        if (_disposed || !_nativeMedia)
        {
            return Task.CompletedTask;
        }

        return OnLocalMediaStateChanged(_localMicOn, true, _localCameraOn, enabled, false);
    }

    [JSInvokable]
    public Task OnLocalMediaStateChanged(bool micOn, bool hasMic, bool cameraOn, bool screenOn, bool screenWithAudio)
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        _localMicOn = micOn;
        _hasMic = hasMic;
        var wasCameraOn = _localCameraOn;
        _localCameraOn = cameraOn;
        var wasScreenOn = _localScreenOn;
        var hadScreenAudio = _localScreenWithAudio;
        _localScreenOn = screenOn;
        _localScreenWithAudio = screenWithAudio;

        if (cameraOn && !wasCameraOn)
        {
            _ = RefreshCameraOptionsAsync();
        }
        else if (!cameraOn && !_cameraOptionsBusy)
        {
            _showCameraDialog = false;
            _cameraDevices = [];
            _activeCameraId = string.Empty;
            _currentCameraId = string.Empty;
            _cameraTorchSupported = false;
            _cameraTorchOn = false;
            _cameraOptionsError = null;
        }

        if (!screenOn)
        {
            _localScreenAudioEnabled = false;
            _screenAudioWarningShown = false;
        }
        else if (!wasScreenOn || (!hadScreenAudio && screenWithAudio))
        {
            _localScreenAudioEnabled = screenWithAudio;
        }

        if (screenOn && screenWithAudio)
        {
            _screenAudioWarningShown = false;
        }
        else if (screenOn && _isFirefox && !_screenAudioWarningShown)
        {
            _screenAudioWarningShown = true;
            Toasts.Show(
                "O Firefox não captura áudio da tela. O microfone continua funcionando; para transmitir som, use Chrome ou Edge.",
                ToastKind.Info);
        }

        if (_joined)
        {
            Rooms.UpdateMediaState(Code, Guest.Id, micOn, cameraOn, screenOn, screenWithAudio);
        }

        _ = InvokeAsync(StateHasChanged);
        return Task.CompletedTask;
    }

    [JSInvokable]
    public Task OnSpeakingChanged(bool speaking)
    {
        if (!_disposed && _joined)
        {
            Rooms.UpdateSpeaking(Code, Guest.Id, speaking);
        }

        return Task.CompletedTask;
    }

    [JSInvokable]
    public Task OnAudioPlaybackBlocked(bool blocked)
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        if (_audioBlocked != blocked)
        {
            _audioBlocked = blocked;
            _ = InvokeAsync(StateHasChanged);
        }

        return Task.CompletedTask;
    }

    [JSInvokable]
    public Task OnMediaError(string context, string message)
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        Toasts.Show(string.IsNullOrWhiteSpace(message) ? "Não foi possível acessar esse dispositivo." : message, ToastKind.Error, 6500);

        if (string.Equals(context, "connection", StringComparison.Ordinal))
        {
            _mediaReconnecting = false;
            StateHasChanged();
        }

        return Task.CompletedTask;
    }

    /// <summary>O servidor de mídia caiu; o cliente tenta reconectar sozinho.</summary>
    public Task OnMediaReconnecting()
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        _mediaReconnecting = true;
        StateHasChanged();
        return Task.CompletedTask;
    }

    /// <summary>Reconexão concluída: microfone e câmera ativos voltam sozinhos.</summary>
    public Task OnMediaRecovered(string? message)
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        _mediaReconnecting = false;
        StateHasChanged();

        if (!string.IsNullOrWhiteSpace(message))
        {
            Toasts.Show(message, ToastKind.Success, 5000);
        }

        return Task.CompletedTask;
    }

    private async Task ToggleMicrophoneAsync()
    {
        if (_actionPending is not null)
        {
            return;
        }

        if (_nativeMedia)
        {
            _actionPending = "mic";
            var nextMic = !_localMicOn;
            try
            {
                await JS.InvokeVoidAsync("onda.setNativeMic", nextMic);
                await OnLocalMediaStateChanged(nextMic, true, false, false, false);
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                Toasts.Show("Não foi possível alterar o microfone.", ToastKind.Error);
            }
            finally
            {
                _actionPending = null;
                StateHasChanged();
            }
            return;
        }

        if (_jsModule is null)
        {
            return;
        }

        _actionPending = "mic";
        try
        {
            await _jsModule.InvokeVoidAsync("toggleMicrophone");
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            Toasts.Show("Não foi possível alterar o microfone.", ToastKind.Error);
        }
        finally
        {
            _actionPending = null;
            StateHasChanged();
        }
    }

    private async Task ToggleCameraAsync()
    {
        if (_actionPending is not null)
        {
            return;
        }

        if (_nativeMedia)
        {
            _actionPending = "camera";
            var nextCamera = !_localCameraOn;
            try
            {
                var enabled = await JS.InvokeAsync<bool>("onda.setNativeCamera", nextCamera);
                await OnLocalMediaStateChanged(_localMicOn, true, enabled, false, false);
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                Toasts.Show("Não foi possível alterar a câmera.", ToastKind.Error);
            }
            finally
            {
                _actionPending = null;
                StateHasChanged();
            }
            return;
        }

        if (_jsModule is null)
        {
            return;
        }

        _actionPending = "camera";
        try
        {
            await _jsModule.InvokeVoidAsync("toggleCamera");
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            Toasts.Show("Não foi possível alterar a câmera.", ToastKind.Error);
        }
        finally
        {
            _actionPending = null;
            StateHasChanged();
        }
    }

    private async Task OpenCameraDialogAsync()
    {
        _cameraOptionsError = null;
        await RefreshCameraOptionsAsync();
        _showCameraDialog = true;
        StateHasChanged();
    }

    private async Task RefreshCameraOptionsAsync()
    {
        if ((!_nativeMedia && _jsModule is null) || !_localCameraOn)
        {
            return;
        }

        try
        {
            var options = _nativeMedia
                ? await JS.InvokeAsync<CameraOptionsView>("onda.getNativeCameraOptions")
                : await _jsModule!.InvokeAsync<CameraOptionsView>("getCameraOptions");
            if (options is null)
            {
                return;
            }

            _cameraDevices = options.Devices ?? [];
            _cameraTorchSupported = options.TorchSupported;
            _cameraTorchOn = options.TorchOn;
            _cameraOptionsError = null;

            var active = options.ActiveDeviceId;
            if (string.IsNullOrWhiteSpace(active) ||
                !_cameraDevices.Any(device => device.DeviceId == active))
            {
                active = _cameraDevices.FirstOrDefault()?.DeviceId ?? string.Empty;
            }

            _currentCameraId = active;
            _activeCameraId = active;
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            _cameraOptionsError = "Não foi possível consultar as câmeras.";
        }

        if (!_disposed)
        {
            StateHasChanged();
        }
    }

    private async Task SwitchCameraAsync()
    {
        if ((!_nativeMedia && _jsModule is null) ||
            _cameraOptionsBusy ||
            string.IsNullOrWhiteSpace(_activeCameraId) ||
            _activeCameraId == _currentCameraId)
        {
            return;
        }

        var target = _activeCameraId;
        _cameraOptionsBusy = true;
        _cameraOptionsError = null;
        try
        {
            var changed = _nativeMedia
                ? await JS.InvokeAsync<bool>("onda.switchNativeCamera", target)
                : await _jsModule!.InvokeAsync<bool>("switchCamera", target);
            if (!changed)
            {
                _cameraOptionsError = "Não foi possível trocar a câmera. Verifique a permissão do navegador.";
                _activeCameraId = _currentCameraId;
            }
            else if (_nativeMedia)
            {
                // CameraX switches asynchronously; give it a moment so the
                // torch capability is reported for the new camera.
                await Task.Delay(350);
            }

            await RefreshCameraOptionsAsync();
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            _cameraOptionsError = "Não foi possível trocar a câmera.";
            _activeCameraId = _currentCameraId;
        }
        finally
        {
            _cameraOptionsBusy = false;
            StateHasChanged();
        }
    }

    private async Task ToggleCameraTorchAsync(ChangeEventArgs args)
    {
        if ((!_nativeMedia && _jsModule is null) || _cameraOptionsBusy)
        {
            return;
        }

        var enabled = args.Value is bool value && value;
        _cameraOptionsBusy = true;
        _cameraOptionsError = null;
        try
        {
            var changed = _nativeMedia
                ? await JS.InvokeAsync<bool>("onda.setNativeCameraTorch", enabled)
                : await _jsModule!.InvokeAsync<bool>("setCameraTorch", enabled);
            if (changed)
            {
                _cameraTorchOn = enabled;
            }
            else
            {
                _cameraTorchOn = !enabled;
                _cameraOptionsError = "Esta câmera não permitiu alterar a lanterna.";
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            _cameraTorchOn = !enabled;
            _cameraOptionsError = "Não foi possível alterar a lanterna.";
        }
        finally
        {
            _cameraOptionsBusy = false;
            StateHasChanged();
        }
    }

    private void CloseCameraDialog() => _showCameraDialog = false;

    private static string CameraLabel(CameraDeviceView device)
    {
        var facing = device.Facing switch
        {
            "environment" => "Traseira",
            "user" => "Frontal",
            _ => null
        };

        if (string.IsNullOrWhiteSpace(facing))
        {
            return device.Label;
        }

        var label = device.Label.ToLowerInvariant();
        var alreadyDescribesFacing = device.Facing == "environment"
            ? label.Contains("traseira") || label.Contains("back") || label.Contains("rear") ||
              label.Contains("environment")
            : label.Contains("frontal") || label.Contains("front") || label.Contains("user");

        return alreadyDescribesFacing ? device.Label : $"{facing} · {device.Label}";
    }

    private async Task ToggleScreenAsync()
    {
        if (_actionPending is not null)
        {
            return;
        }

        if (_nativeMedia)
        {
            await ToggleNativeScreenAsync();
            return;
        }

        if (_jsModule is null)
        {
            return;
        }

        _actionPending = "screen";
        try
        {
            await _jsModule.InvokeVoidAsync("toggleScreenShare", CanUseScreenAudio);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            Toasts.Show("Não foi possível compartilhar a tela.", ToastKind.Error);
        }
        finally
        {
            _actionPending = null;
            StateHasChanged();
        }
    }

    private async Task ToggleNativeScreenAsync()
    {
        var wasSharing = _localScreenOn;
        _actionPending = "screen";
        StateHasChanged();
        try
        {
            if (wasSharing)
            {
                await JS.InvokeVoidAsync("onda.stopNativeScreenShare");
            }
            else
            {
                var requested = await JS.InvokeAsync<bool>(
                    "onda.startNativeScreenShare",
                    ToJsQuality(_screenQuality));
                if (!requested)
                {
                    Toasts.Show("Não foi possível solicitar o compartilhamento de tela.", ToastKind.Error);
                    return;
                }
            }

            var targetState = !wasSharing;
            var observed = false;
            for (var attempt = 0; attempt < 12; attempt++)
            {
                await Task.Delay(500);
                var current = await JS.InvokeAsync<bool>("onda.getNativeScreenShare");
                if (current == targetState)
                {
                    observed = true;
                    break;
                }
            }

            var screenOn = await JS.InvokeAsync<bool>("onda.getNativeScreenShare");
            var cameraOn = await JS.InvokeAsync<bool>("onda.getNativeCamera");
            var micOn = await JS.InvokeAsync<bool>("onda.getNativeMic");
            await OnLocalMediaStateChanged(micOn, true, cameraOn, screenOn, false);

            if (!wasSharing && !observed)
            {
                Toasts.Show(
                    "O compartilhamento de tela não foi autorizado.",
                    ToastKind.Info);
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            Toasts.Show("Não foi possível compartilhar a tela.", ToastKind.Error);
        }
        finally
        {
            _actionPending = null;
            StateHasChanged();
        }
    }

    private async Task SwitchScreenAsync()
    {
        if (_jsModule is null || _actionPending is not null || !_localScreenOn)
        {
            return;
        }

        _actionPending = "screen";
        try
        {
            await _jsModule.InvokeAsync<bool>("switchScreenSource", CanUseScreenAudio);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            Toasts.Show("Não foi possível trocar a tela compartilhada.", ToastKind.Error);
        }
        finally
        {
            _actionPending = null;
            StateHasChanged();
        }
    }

    private async Task ToggleScreenAudioAsync()
    {
        if (_jsModule is null || _actionPending is not null || !_localScreenWithAudio ||
            !CanUseScreenAudio)
        {
            return;
        }

        var nextEnabled = !_localScreenAudioEnabled;
        _actionPending = "screen-audio";
        try
        {
            var changed = await _jsModule.InvokeAsync<bool>("setScreenAudioEnabled", nextEnabled);
            if (changed)
            {
                _localScreenAudioEnabled = nextEnabled;
                if (_joined)
                {
                    Rooms.UpdateMediaState(
                        Code,
                        Guest.Id,
                        _localMicOn,
                        _localCameraOn,
                        _localScreenOn,
                        _localScreenWithAudio);
                }
                Toasts.Show(
                    nextEnabled ? "Áudio da tela ativado." : "Áudio da tela silenciado.",
                    ToastKind.Info);
            }
            else
            {
                Toasts.Show("Esta transmissão não tem uma faixa de áudio da tela.", ToastKind.Error);
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            Toasts.Show("Não foi possível alterar o áudio da tela.", ToastKind.Error);
        }
        finally
        {
            _actionPending = null;
            StateHasChanged();
        }
    }

    private string ScreenAudioLabel => !CanUseScreenAudio
        ? "Bloqueado"
        : !_localScreenWithAudio
            ? "Sem áudio"
            : _localScreenAudioEnabled ? "Som" : "Mudo";

    private string ScreenAudioActionLabel => !CanUseScreenAudio
        ? "Som da tela bloqueado pelo administrador"
        : !_localScreenWithAudio
            ? "Áudio da tela indisponível"
            : _localScreenAudioEnabled ? "Silenciar áudio da tela" : "Ativar áudio da tela";

    private string ScreenAudioTitle => !CanUseScreenAudio
        ? "O administrador bloqueou o som da tela."
        : !_localScreenWithAudio
            ? (_isFirefox
                ? "O Firefox não captura áudio da tela. Para transmitir som, use Chrome ou Edge."
                : "Esta transmissão não foi iniciada com áudio. Troque a tela para incluir som.")
            : _localScreenAudioEnabled ? "Silenciar áudio da tela" : "Ativar áudio da tela";

    private async Task ResumeAudioAsync()
    {
        if (_jsModule is null)
        {
            return;
        }

        try
        {
            await _jsModule.InvokeVoidAsync("resumeAudioPlayback");
            _audioBlocked = false;
            StateHasChanged();
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            Toasts.Show("Não foi possível ativar o áudio. Tente novamente.", ToastKind.Error);
        }
    }

    private async Task TogglePipAsync()
    {
        try
        {
            var target = PipTarget;
            if (target is null)
            {
                Toasts.Show("Ainda não há ninguém na sala para mostrar.", ToastKind.Info, 5000);
                return;
            }

            var opened = await JS.InvokeAsync<bool>(
                "onda.toggleParticipantPip",
                new
                {
                    id = target.Id,
                    name = target.Name,
                    tone = target.ColorIndex,
                    speaking = target.Speaking,
                    follow = PipFollowsActiveSpeaker,
                    selfId = Guest.Id
                });

            if (!opened)
            {
                Toasts.Show(
                    "O picture-in-picture não está disponível neste navegador.",
                    ToastKind.Info,
                    6000);
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            Toasts.Show("Não foi possível abrir o picture-in-picture.", ToastKind.Error);
        }
    }

    private void FocusShare(string peerId) => FocusParticipant(peerId);

    private void FocusParticipant(string peerId)
    {
        if (string.IsNullOrWhiteSpace(peerId))
        {
            return;
        }

        _focusedPeerId = _focusedPeerId == peerId ? null : peerId;
        _panelOpen = false;
        _ = UpdatePipFocusAsync();
    }

    private async Task TogglePinnedPipAsync()
    {
        var focused = FocusedParticipant;
        if (focused is null || focused.Id == Guest.Id)
        {
            return;
        }

        _pinnedPipPeerId = _pinnedPipPeerId == focused.Id
            ? null
            : focused.Id;

        await UpdatePipFocusAsync();
    }

    private void ClearFocus()
    {
        _focusedPeerId = null;
        _pinnedPipPeerId = null;
        _ = UpdatePipFocusAsync();
    }

    private async Task UpdatePipFocusAsync()
    {
        try
        {
            var target = PipTarget;
            object? payload = target is null
                ? null
                : new
                {
                    id = target.Id,
                    name = target.Name,
                    tone = target.ColorIndex,
                    speaking = target.Speaking,
                    follow = PipFollowsActiveSpeaker,
                    selfId = Guest.Id
                };
            await JS.InvokeVoidAsync("onda.updatePipTarget", payload);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            // O circuito pode estar sendo encerrado durante a troca de foco.
        }

        try
        {
            if (_jsModule is not null)
            {
                await _jsModule.InvokeVoidAsync("setPipFocus", _pinnedPipPeerId);
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or ObjectDisposedException)
        {
            // A camada nativa ou o circuito pode não estar disponível.
        }
    }

    private async Task SetMediaFitAsync(bool contain)
    {
        if (_mediaFit == contain)
        {
            return;
        }

        _mediaFit = contain;
        try
        {
            await JS.InvokeVoidAsync("onda.setMediaFit", contain ? "contain" : "cover");
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
        {
            // The preference still applies to the current session.
        }
    }

    private async Task ToggleRoomFullscreenAsync()
    {
        try
        {
            var entered = await JS.InvokeAsync<bool>("onda.toggleFullscreen", ".room-app");
            if (!entered)
            {
                Toasts.Show("Este navegador não permitiu entrar em tela cheia.", ToastKind.Error);
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            Toasts.Show("Não foi possível alternar a tela cheia.", ToastKind.Error);
        }
    }

    private void OpenChat()
    {
        _showChat = true;
        _panelOpen = true;
        _unreadChat = 0;
        _scrollChatPending = true;
    }

    private void OpenPeople()
    {
        _showChat = false;
        _panelOpen = true;
    }

    private void ClosePanel()
    {
        _panelOpen = false;
        _showChat = false;
    }

    private void ToggleVolumePanel(string peerId)
    {
        _volumePeerId = _volumePeerId == peerId ? null : peerId;
    }

    private async Task LoadInstallContextAsync()
    {
        try
        {
            var context = await JS.InvokeAsync<RoomInstallContext>("onda.getInstallContext");
            if (context is null)
            {
                return;
            }

            _installDesktopApp = context.IsDesktopApp;
            _installStandalone = context.IsStandalone;
            _installMobile = context.IsMobile;
            _installContextLoaded = true;
            if (ShowCompanionAppOption)
            {
                _companionAppUrl = BuildCompanionAppUrl();
            }

            if (!_disposed)
            {
                StateHasChanged();
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            // Sem a detecção, não mostramos um botão que talvez não se aplique.
        }
    }

    private void OpenInstallDialog()
    {
        _showInstallDialog = true;
    }

    private void CloseInstallDialog() => _showInstallDialog = false;

    private int GetVolume(string channel, string peerId)
    {
        var values = channel == ScreenChannel ? _screenVolumes : _voiceVolumes;
        return values.TryGetValue(peerId, out var value) ? value : 80;
    }

    private string VolumeIconFor(string peerId)
    {
        if (GetVolume(VoiceChannel, peerId) == 0 && GetVolume(ScreenChannel, peerId) == 0)
        {
            return "volume-off";
        }

        return GetVolume(VoiceChannel, peerId) == 0 ? "volume-off" : "volume";
    }

    private void ChangeVolume(string peerId, string channel, ChangeEventArgs args)
    {
        if (!int.TryParse(args.Value?.ToString(), out var value))
        {
            return;
        }

        SetVolume(peerId, channel, Math.Clamp(value, 0, 100));
    }

    private void ToggleMute(string peerId, string channel)
    {
        var current = GetVolume(channel, peerId);
        SetVolume(peerId, channel, current == 0 ? 80 : 0);
    }

    private void SetVolume(string peerId, string channel, int value)
    {
        var values = channel == ScreenChannel ? _screenVolumes : _voiceVolumes;
        values[peerId] = value;
        _ = ApplyVolumeAsync(peerId, channel, value);
        StateHasChanged();
    }

    private async Task ApplyVolumeAsync(string peerId, string channel, int value)
    {
        if (_jsModule is null)
        {
            return;
        }

        try
        {
            await _jsModule.InvokeVoidAsync("setPeerVolume", peerId, channel, value / 100.0);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            // Volume will be re-applied when the next audio track arrives.
        }
    }

    private async Task PushInitialVolumesAsync()
    {
        if (_jsModule is null || _room is null)
        {
            return;
        }

        foreach (var participant in _room.Participants.Where(p => p.Id != Guest.Id))
        {
            try
            {
                await _jsModule.InvokeVoidAsync("setPeerVolume", participant.Id, VoiceChannel, GetVolume(VoiceChannel, participant.Id) / 100.0);
                await _jsModule.InvokeVoidAsync("setPeerVolume", participant.Id, ScreenChannel, GetVolume(ScreenChannel, participant.Id) / 100.0);
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                break;
            }
        }
    }

    private async Task SendChatAsync()
    {
        if (_chatSending || _room is null)
        {
            return;
        }

        _chatError = null;
        if (!InputRules.TryNormalizeChat(_chatDraft, out _, out var validationError))
        {
            _chatError = validationError;
            return;
        }

        _chatSending = true;
        try
        {
            if (Rooms.SendChatMessage(Code, Guest.Id, _chatDraft, out var error))
            {
                _chatDraft = string.Empty;
                _scrollChatPending = true;
                _unreadChat = 0;
            }
            else
            {
                _chatError = error ?? "Não foi possível enviar a mensagem.";
            }
        }
        finally
        {
            _chatSending = false;
            StateHasChanged();
        }
    }

    private async Task ScrollChatAsync()
    {
        if (!_scrollChatPending)
        {
            return;
        }

        _scrollChatPending = false;
        if (!_showChat || _chatPanel is null)
        {
            return;
        }

        await _chatPanel.ScrollToBottomAsync();
    }

    private async Task JoinFromGateAsync()
    {
        if (_joining || _roomInfo is null)
        {
            return;
        }

        _joining = true;
        _gateError = null;
        try
        {
            await Task.Delay(180);
            var result = Rooms.JoinRoom(Code, Guest.Id, Guest.AvatarTone, Guest.Name, _gatePassword, _deviceFingerprint);
            if (result.Status == JoinRoomStatus.Success && result.Room is not null)
            {
                EnterRoom(result);
            }
            else if (result.Status == JoinRoomStatus.Banned)
            {
                ShowModerationNotice(new ModerationNoticeView(
                    "ban",
                    result.Ban?.Reason ?? result.Error,
                    result.Ban?.ExpiresAt,
                    result.Ban?.Permanent ?? true));
            }
            else
            {
                _gateError = result.Error ?? "Não foi possível entrar na sala.";
                _roomInfo = Rooms.GetRoomInfo(Code, Guest.Id) ?? _roomInfo;
            }
        }
        finally
        {
            _joining = false;
            StateHasChanged();
        }
    }

    private Task JoinWithoutPasswordAsync() => JoinRoomWithoutPasswordCoreAsync();

    private async Task JoinRoomWithoutPasswordCoreAsync()
    {
        if (_joining || _roomInfo is null)
        {
            return;
        }

        _joining = true;
        _gateError = null;
        try
        {
            await Task.Delay(140);
            var result = Rooms.JoinRoom(Code, Guest.Id, Guest.AvatarTone, Guest.Name, null, _deviceFingerprint);
            if (result.Status == JoinRoomStatus.Success && result.Room is not null)
            {
                EnterRoom(result);
            }
            else if (result.Status == JoinRoomStatus.Banned)
            {
                ShowModerationNotice(new ModerationNoticeView(
                    "ban",
                    result.Ban?.Reason ?? result.Error,
                    result.Ban?.ExpiresAt,
                    result.Ban?.Permanent ?? true));
            }
            else
            {
                _gateError = result.Error ?? "Não foi possível entrar na sala.";
                _roomInfo = Rooms.GetRoomInfo(Code, Guest.Id) ?? _roomInfo;
            }
        }
        finally
        {
            _joining = false;
            StateHasChanged();
        }
    }

    private Task RefreshGateAsync()
    {
        _roomInfo = Rooms.GetRoomInfo(Code, Guest.Id);
        if (_roomInfo is null)
        {
            _notFound = true;
        }

        _gateError = null;
        StateHasChanged();
        return Task.CompletedTask;
    }

    private void ToggleSettingsMenu()
    {
        _shareMenuOpen = false;
        _settingsMenuOpen = !_settingsMenuOpen;
        if (_settingsMenuOpen && ShowCompanionAppOption)
        {
            _companionAppUrl = BuildCompanionAppUrl();
        }
    }

    private string BuildCompanionAppUrl()
    {
        var baseLink = $"onda://sala/{Uri.EscapeDataString(Code)}";
        var handoff = Rooms.CreateHandoffToken(Code, Guest.Id);
        return handoff.Success && !string.IsNullOrWhiteSpace(handoff.Token)
            ? $"{baseLink}?handoff={Uri.EscapeDataString(handoff.Token)}"
            : baseLink;
    }

    private void ToggleShareMenu()
    {
        _settingsMenuOpen = false;
        _shareMenuOpen = !_shareMenuOpen;
    }

    private void CloseRoomMenus()
    {
        _settingsMenuOpen = false;
        _shareMenuOpen = false;
    }

    private async Task OpenNotificationSettingsFromMenuAsync()
    {
        CloseRoomMenus();
        try
        {
            var json = await JS.InvokeAsync<string>("onda.getNotificationSettings");
            var loaded = JsonSerializer.Deserialize<NotificationSettingsView>(json, QualityJsonOptions);
            if (loaded is not null)
            {
                _joinSoundEnabled = loaded.JoinSound;
                _leaveSoundEnabled = loaded.LeaveSound;
                _messageSoundEnabled = loaded.MessageSound;
                _chatNotificationsEnabled = loaded.ChatNotifications;
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or JsonException)
        {
            // Keep the defaults if preferences cannot be read.
        }

        _showNotificationsDialog = true;
    }

    private void CloseNotificationSettings()
    {
        _showNotificationsDialog = false;
    }

    private async Task ToggleJoinSoundAsync(ChangeEventArgs args)
    {
        _joinSoundEnabled = args.Value is true;
        await SaveNotificationSettingsAsync();
    }

    private async Task ToggleLeaveSoundAsync(ChangeEventArgs args)
    {
        _leaveSoundEnabled = args.Value is true;
        await SaveNotificationSettingsAsync();
    }

    private async Task ToggleMessageSoundAsync(ChangeEventArgs args)
    {
        _messageSoundEnabled = args.Value is true;
        await SaveNotificationSettingsAsync();
    }

    private async Task ToggleChatNotificationsAsync(ChangeEventArgs args)
    {
        _chatNotificationsEnabled = args.Value is true;
        await SaveNotificationSettingsAsync();
    }

    private async Task SaveNotificationSettingsAsync()
    {
        if (_notificationSettingsBusy)
        {
            return;
        }

        _notificationSettingsBusy = true;
        StateHasChanged();
        try
        {
            var request = new NotificationSettingsRequest(
                _joinSoundEnabled,
                _leaveSoundEnabled,
                _messageSoundEnabled,
                _chatNotificationsEnabled);
            var json = JsonSerializer.Serialize(request, QualityJsonOptions);
            var response = await JS.InvokeAsync<string>("onda.saveNotificationSettings", json);
            var applied = JsonSerializer.Deserialize<NotificationSettingsView>(response, QualityJsonOptions);
            if (applied is not null)
            {
                _joinSoundEnabled = applied.JoinSound;
                _leaveSoundEnabled = applied.LeaveSound;
                _messageSoundEnabled = applied.MessageSound;
                _chatNotificationsEnabled = applied.ChatNotifications;
                if (request.ChatNotifications &&
                    !applied.ChatNotifications &&
                    !string.Equals(applied.Permission, "granted", StringComparison.Ordinal))
                {
                    Toasts.Show(
                        "As notificações do sistema não foram autorizadas neste dispositivo.",
                        ToastKind.Info,
                        6000);
                }
                else if (request.ChatNotifications &&
                         string.Equals(applied.Permission, "requested", StringComparison.Ordinal))
                {
                    Toasts.Show(
                        "Autorize as notificações do Onda no sistema para recebê-las.",
                        ToastKind.Info,
                        6000);
                }
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or JsonException)
        {
            Toasts.Show("Não foi possível salvar as preferências de notificação.", ToastKind.Error);
        }
        finally
        {
            _notificationSettingsBusy = false;
            StateHasChanged();
        }
    }

    private async Task TestChatNotificationAsync()
    {
        try
        {
            var sent = await JS.InvokeAsync<bool>(
                "onda.testChatNotification",
                "Onda",
                "Notificação de teste do chat.",
                _room?.Name ?? "Onda",
                Code);
            Toasts.Show(
                sent
                    ? "Notificação de teste enviada."
                    : "Não foi possível mostrar a notificação neste dispositivo.",
                sent ? ToastKind.Success : ToastKind.Error);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            Toasts.Show("Não foi possível testar a notificação.", ToastKind.Error);
        }
    }

    private void PlayRoomSound(string kind)
    {        _ = InvokeAsync(async () =>
        {
            try
            {
                await JS.InvokeVoidAsync("onda.playRoomSound", kind);
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                // The sound is optional and the circuit may be going away.
            }
        });
    }

    private void NotifyChat(ChatMessageView message)
    {
        _ = InvokeAsync(async () =>
        {
            try
            {
                await JS.InvokeVoidAsync(
                    "onda.showChatNotification",
                    message.SenderName,
                    message.Text,
                    _room?.Name ?? "Onda",
                    Code);
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                // Notifications are optional.
            }
        });
    }

    private void OpenInstallDialogFromMenu()
    {
        CloseRoomMenus();
        OpenInstallDialog();
    }

    private async Task OpenAudioSettingsFromMenuAsync()
    {
        CloseRoomMenus();
        await OpenAudioRouteDialogAsync();
    }

    private async Task OpenQualitySettingsFromMenu()
    {
        CloseRoomMenus();
        await OpenQualityDialog();
    }

    private async Task CopyRoomLinkFromMenuAsync()
    {
        CloseRoomMenus();
        await CopyRoomLinkAsync();
    }

    private string ShareMessage =>
        $"Entre na sala {_room?.Name ?? "Onda"} no Onda. {RoomUrl}";

    private string ShareMessageEncoded => Uri.EscapeDataString(ShareMessage);

    private string ShareUrlEncoded => Uri.EscapeDataString(RoomUrl);

    private string ShareSubjectEncoded =>
        Uri.EscapeDataString($"Convite para {_room?.Name ?? "Onda"}");

    private string WhatsAppShareUrl => $"https://wa.me/?text={ShareMessageEncoded}";

    private string TelegramShareUrl =>
        $"https://t.me/share/url?url={ShareUrlEncoded}&text={ShareMessageEncoded}";

    private string EmailShareUrl =>
        $"mailto:?subject={ShareSubjectEncoded}&body={ShareMessageEncoded}";

    private string FacebookShareUrl =>
        $"https://www.facebook.com/sharer/sharer.php?u={ShareUrlEncoded}";

    private string XShareUrl =>
        $"https://twitter.com/intent/tweet?url={ShareUrlEncoded}&text={ShareMessageEncoded}";

    private string LinkedInShareUrl =>
        $"https://www.linkedin.com/sharing/share-offsite/?url={ShareUrlEncoded}";

    private async Task ShareRoomLinkFromMenuAsync()
    {
        CloseRoomMenus();
        if (_installDesktopApp)
        {
            _shareHubOpen = true;
            StateHasChanged();
            return;
        }

        await ShareRoomLinkAsync();
    }

    private void CloseShareHub()
    {
        _shareHubOpen = false;
    }

    private async Task ShareRoomLinkAsync()
    {
        try
        {
            var result = await JS.InvokeAsync<string>(
                "onda.shareRoomLink",
                new
                {
                    title = _room?.Name ?? "Onda",
                    text = $"Entre na sala {_room?.Name ?? "Onda"} no Onda.",
                    url = RoomUrl
                });

            if (string.IsNullOrEmpty(result) ||
                string.Equals(result, "unsupported", StringComparison.Ordinal))
            {
                await CopyRoomLinkAsync();
            }
            else if (string.Equals(result, "failed", StringComparison.Ordinal))
            {
                Toasts.Show("Não foi possível abrir o compartilhamento.", ToastKind.Error);
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            await CopyRoomLinkAsync();
        }
    }

    private async Task CopyRoomLinkAsync()
    {
        try
        {
            var copied = await JS.InvokeAsync<bool>("onda.copyText", RoomUrl);
            Toasts.Show(
                copied ? "Link copiado. Agora é só passar a onda." : "Não foi possível copiar o link.",
                copied ? ToastKind.Success : ToastKind.Error);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            Toasts.Show("Não foi possível copiar o link.", ToastKind.Error);
        }
    }

    [JSInvokable]
    public Task OnExitRequested()
    {
        return InvokeAsync(() =>
        {
            if (_disposed || !_joined)
            {
                return;
            }

            _showExitDialog = true;
            StateHasChanged();
        });
    }

    private Task RequestRoomExitAsync()
    {
        if (_leaveBusy)
        {
            return Task.CompletedTask;
        }

        _showExitDialog = true;
        StateHasChanged();
        return Task.CompletedTask;
    }

    private void CancelRoomExit() => _showExitDialog = false;

    [JSInvokable]
    public Task OnRefreshRequested()
    {
        return InvokeAsync(() =>
        {
            if (_disposed || !_joined)
            {
                return;
            }

            _showRefreshDialog = true;
            StateHasChanged();
        });
    }

    private void CancelRoomRefresh() => _showRefreshDialog = false;

    private void DismissSecondTabWarning() => _secondTabWarning = false;

    /// <summary>
    /// Called when the connection comes back after the presence watchdog already
    /// removed this guest. Without the rejoin the participant would stay
    /// invisible for the rest of the circuit.
    /// </summary>
    private Task HandlePresenceRestoreAsync() => InvokeAsync(async () =>
    {
        if (_disposed || !_joined)
        {
            return;
        }

        try
        {
            var result = Rooms.JoinRoom(
                Code,
                Guest.Id,
                Guest.AvatarTone,
                Guest.Name,
                _joinPassword,
                _deviceFingerprint);
            if (result.Status != JoinRoomStatus.Success || result.Room is null)
            {
                return;
            }

            _presenceToken = result.PresenceToken ?? _presenceToken;
            ApplyRoom(result.Room, initial: false);
            await JS.InvokeVoidAsync("onda.startPresenceHeartbeat", Code, Guest.Id, _presenceToken);
            StateHasChanged();
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
        {
            // Sem o heartbeat restaurado, recarregar a página resolve.
        }
    });

    private async Task ConfirmRoomRefreshAsync()
    {
        _showRefreshDialog = false;
        await ReloadPageAsync();
    }

    private async Task ConfirmRoomExitAsync()
    {
        if (_leaveBusy)
        {
            return;
        }

        _showExitDialog = false;
        // Saída explícita: a próxima entrada pede a senha novamente.
        Rooms.RevokeRoomAccess(Code, Guest.Id);
        await DisableRoomExitGuardAsync();
        await LeaveRoomAsync();
    }

    private async Task DisableRoomExitGuardAsync()
    {
        if (!_exitGuardStarted)
        {
            return;
        }

        _exitGuardStarted = false;
        try
        {
            await JS.InvokeVoidAsync("onda.setRoomExitGuard", false);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
        {
            // The circuit or browser is already going away.
        }
    }

    private async Task LeaveRoomAsync()
    {
        if (_leaveBusy)
        {
            return;
        }

        _leaveBusy = true;
        try
        {
            StopServerPresenceLoop();
            await DisableRoomExitGuardAsync();
            await ReleaseWakeLockAsync();
            await StopPresenceHeartbeatAsync();
            await StopNativeCallAsync();

            if (_jsModule is not null)
            {
                try
                {
                    await _jsModule.InvokeVoidAsync("disposeRoom");
                }
                catch (Exception ex) when (ex is JSException or JSDisconnectedException)
                {
                    // Navigation can continue even if the media cleanup failed.
                }
            }

            Rooms.LeaveRoom(Code, Guest.Id, closeIfEmpty: true);
            _joined = false;
        }
        finally
        {
            _leaveBusy = false;
            Nav.NavigateTo("/");
        }
    }

    private async Task ReleaseWakeLockAsync()
    {
        _wakeLockRequested = false;
        try
        {
            await JS.InvokeVoidAsync("onda.setWakeLock", false);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
        {
            // Navigation or circuit teardown can make JS unavailable.
        }
    }

    private async Task StopNativeCallAsync()
    {
        if (!_nativeMedia)
        {
            return;
        }

        _nativeMedia = false;
        PresenceWatchdog.SetPreserve(false);
        try
        {
            await JS.InvokeVoidAsync("onda.stopNativeCall");
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
        {
            // The native service is also stopped when the app process exits.
        }
    }

    private async Task StopPresenceHeartbeatAsync()
    {
        _presenceHeartbeatStarted = false;
        try
        {
            await JS.InvokeVoidAsync("onda.stopPresenceHeartbeat");
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
        {
            // The native service handles presence in background mode.
        }
    }

    private async Task GoHomeAsync()
    {
        await LeaveRoomAsync();
    }

    private async Task ReloadPageAsync()
    {
        await DisableRoomExitGuardAsync();
        try
        {
            await JS.InvokeVoidAsync("onda.reloadPage");
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            Nav.NavigateTo(RoomUrl, forceLoad: true);
        }
    }

    private void OpenNameDialog()
    {
        _nameDraft = Guest.Name;
        _nameError = null;
        _showNameDialog = true;
    }

    private async Task OpenQualityDialog()
    {
        _qualityDraft = _screenQuality.Clone();
        _cameraQualityDraft = _cameraQuality.Clone();
        _qualityTab = "screen";
        _showQualityDialog = true;
        await DetectCapabilitiesAsync();
    }

    private async Task DetectCapabilitiesAsync()
    {
        if (_jsModule is null)
        {
            return;
        }

        _capabilitiesLoading = true;
        StateHasChanged();

        try
        {
            _screenCapabilities = await _jsModule.InvokeAsync<TrackCapabilitiesView>("getScreenCapabilities");
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            _screenCapabilities = null;
        }

        try
        {
            _cameraCapabilities = await _jsModule.InvokeAsync<TrackCapabilitiesView>("getCameraCapabilities");
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            _cameraCapabilities = null;
        }

        if (_screenCapabilities is not null)
        {
            _qualityDraft.Height = ClampHeight(
                _qualityDraft.Height,
                ScreenHeightOptions,
                720);
            _qualityDraft.FrameRate = ClampFrameRate(
                _qualityDraft.FrameRate,
                ScreenFrameRateOptions,
                30);
        }

        if (_cameraCapabilities is not null)
        {
            _cameraQualityDraft.Height = ClampHeight(
                _cameraQualityDraft.Height,
                CameraHeightOptions,
                720);
            _cameraQualityDraft.FrameRate = ClampFrameRate(
                _cameraQualityDraft.FrameRate,
                CameraFrameRateOptions,
                30);
        }

        _capabilitiesLoading = false;
        StateHasChanged();
    }

    private void SetQualityTab(string tab)
    {
        _qualityTab = tab == "camera" ? "camera" : "screen";
    }

    private bool IsScreenPresetAvailable(string preset)
    {
        if (_screenCapabilities is null)
        {
            return true;
        }

        var quality = ScreenShareQuality.ForPreset(preset);
        return quality.Height <= _screenCapabilities.MaxHeight &&
            quality.FrameRate <= _screenCapabilities.MaxFrameRate;
    }

    private void CloseQualityDialog() => _showQualityDialog = false;

    private async Task OpenAudioRouteDialogAsync()
    {
        if (!_nativeMedia && _jsModule is null)
        {
            return;
        }

        _audioNativeMode = _nativeMedia;
        _showAudioRouteDialog = true;
        if (_nativeMedia)
        {
            await RefreshAudioRouteAsync();
            await RefreshNativeOutputVolumeAsync();
        }
        else
        {
            await RefreshWebAudioAsync();
        }
    }

    private void CloseAudioRouteDialog() => _showAudioRouteDialog = false;

    private async Task RefreshNativeOutputVolumeAsync()
    {
        try
        {
            _audioOutputVolume = await JS.InvokeAsync<int>("onda.getNativeOutputVolume");
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            _audioOutputVolume = 100;
        }
    }

    private async Task ToggleNativeRnnoiseAsync(ChangeEventArgs args)
    {
        if (!_nativeMedia || _audioProcessingBusy)
        {
            return;
        }

        var enabled = args.Value is true;
        _nativeRnnoiseEnabled = enabled;
        _audioProcessingBusy = true;
        StateHasChanged();
        try
        {
            var applied = await JS.InvokeAsync<bool>("onda.setNativeRnnoise", enabled);
            if (!applied)
            {
                _nativeRnnoiseEnabled = !enabled;
                Toasts.Show(
                    "Não foi possível alterar o RNNoise no aplicativo.",
                    ToastKind.Error);
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            _nativeRnnoiseEnabled = !enabled;
            Toasts.Show("Não foi possível alterar o RNNoise no aplicativo.", ToastKind.Error);
        }
        finally
        {
            _audioProcessingBusy = false;
            StateHasChanged();
        }
    }

    private async Task ToggleRnnoiseAsync(ChangeEventArgs args)
    {
        if (_nativeMedia || _jsModule is null || _audioProcessingBusy)
        {
            return;
        }

        var enabled = args.Value is true;
        _rnnoiseEnabled = enabled;
        _audioProcessingBusy = true;
        StateHasChanged();
        try
        {
            var applied = await _jsModule.InvokeAsync<bool>("setRnnoiseEnabled", enabled);
            if (!applied)
            {
                _rnnoiseEnabled = false;
                Toasts.Show(
                    "O RNNoise não está disponível neste navegador ou não conseguiu carregar o modelo.",
                    ToastKind.Error,
                    7000);
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            _rnnoiseEnabled = false;
            Toasts.Show("Não foi possível ativar o RNNoise.", ToastKind.Error);
        }
        finally
        {
            _audioProcessingBusy = false;
            StateHasChanged();
        }
    }

    private Task ApplyDialogOutputVolumeAsync() =>
        _audioNativeMode ? ApplyNativeOutputVolumeAsync() : ApplyAudioOutputVolumeAsync();

    private async Task ApplyNativeOutputVolumeAsync()
    {        if (!_audioNativeMode)
        {
            return;
        }

        try
        {
            await JS.InvokeVoidAsync("onda.setNativeOutputVolume", _audioOutputVolume);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            Toasts.Show("Não foi possível alterar o volume.", ToastKind.Error);
        }
    }

    private async Task RefreshWebAudioAsync()
    {
        if (_jsModule is null)
        {
            return;
        }

        _audioRouteBusy = true;
        StateHasChanged();
        try
        {
            var settings = await _jsModule.InvokeAsync<WebAudioSettings>("getAudioSettings");
            _audioInputDevices = settings?.Inputs ?? [];
            _audioOutputDevices = settings?.Outputs ?? [];
            _audioInputDeviceId = settings?.InputDeviceId ?? string.Empty;
            _audioOutputDeviceId = settings?.OutputDeviceId ?? string.Empty;
            _audioInputVolume = (int)Math.Round(Math.Clamp(settings?.InputVolume ?? 1, 0, 1) * 100);
            _audioOutputVolume = (int)Math.Round(Math.Clamp(settings?.OutputVolume ?? 1, 0, 1) * 100);
            _audioCanSelectOutput = settings?.CanSelectOutput ?? false;
            _rnnoiseEnabled = settings?.RnnoiseEnabled ?? false;
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            _audioInputDevices = [];
            _audioOutputDevices = [];
            Toasts.Show("Não foi possível listar os dispositivos de áudio.", ToastKind.Error);
        }
        finally
        {
            _audioRouteBusy = false;
            StateHasChanged();
        }
    }

    private async Task ChangeAudioInputAsync(ChangeEventArgs args)
    {
        if (_jsModule is null || _audioRouteBusy)
        {
            return;
        }

        var deviceId = args.Value?.ToString();
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            return;
        }

        _audioRouteBusy = true;
        try
        {
            await _jsModule.InvokeVoidAsync("switchAudioInput", deviceId);
            await RefreshWebAudioAsync();
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            Toasts.Show("Não foi possível trocar o microfone.", ToastKind.Error);
        }
        finally
        {
            _audioRouteBusy = false;
            StateHasChanged();
        }
    }

    private async Task ChangeAudioOutputAsync(ChangeEventArgs args)
    {
        if (_jsModule is null || _audioRouteBusy)
        {
            return;
        }

        var deviceId = args.Value?.ToString() ?? string.Empty;
        _audioRouteBusy = true;
        try
        {
            await _jsModule.InvokeVoidAsync("setAudioOutputDevice", deviceId);
            await RefreshWebAudioAsync();
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            Toasts.Show("Não foi possível trocar a saída de áudio.", ToastKind.Error);
        }
        finally
        {
            _audioRouteBusy = false;
            StateHasChanged();
        }
    }

    private async Task ApplyAudioInputVolumeAsync()
    {
        if (_jsModule is null || _audioNativeMode)
        {
            return;
        }

        try
        {
            await _jsModule.InvokeVoidAsync("setAudioInputVolume", _audioInputVolume / 100.0);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            // Some browsers do not expose microphone gain.
        }
    }

    private async Task ApplyAudioOutputVolumeAsync()
    {
        if (_jsModule is null || _audioNativeMode)
        {
            return;
        }

        try
        {
            await _jsModule.InvokeVoidAsync("setAudioOutputVolume", _audioOutputVolume / 100.0);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
        }
    }

    private async Task RefreshAudioRouteAsync()
    {
        _audioRouteBusy = true;
        StateHasChanged();
        try
        {
            var json = await JS.InvokeAsync<string>("onda.getNativeAudioDevices");
            var response = JsonSerializer.Deserialize<NativeAudioRouteResponse>(json, QualityJsonOptions);
            _audioRouteDevices = response?.Devices ?? [];
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or JsonException)
        {
            _audioRouteDevices = [];
            Toasts.Show("Não foi possível listar as saídas de áudio.", ToastKind.Error);
        }
        finally
        {
            _audioRouteBusy = false;
            StateHasChanged();
        }
    }

    private async Task SelectAudioRouteAsync(NativeAudioDeviceView device)
    {
        if (!_nativeMedia || _audioRouteBusy)
        {
            return;
        }

        _audioRouteBusy = true;
        StateHasChanged();
        try
        {
            await JS.InvokeVoidAsync("onda.selectNativeAudioDevice", device.Id);
            await RefreshAudioRouteAsync();
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            Toasts.Show("Não foi possível trocar a saída de áudio.", ToastKind.Error);
        }
        finally
        {
            _audioRouteBusy = false;
            StateHasChanged();
        }
    }

    private void ApplyQualityPreset(string preset)
    {
        _qualityDraft = ScreenShareQuality.ForPreset(preset);
    }

    private void MarkQualityCustom()
    {
        _qualityDraft.Preset = ScreenShareQuality.PresetCustom;
    }

    private void ResetQualityDefaults()
    {
        _qualityDraft = ScreenShareQuality.ForPreset(ScreenShareQuality.PresetBalanced);
        _cameraQualityDraft = new CameraQuality().Normalize();
    }

    private void OnQualityBitrateInput(ChangeEventArgs args)
    {
        if (int.TryParse(args.Value?.ToString(), out var bitrate))
        {
            _qualityDraft.BitrateKbps = Math.Clamp(bitrate, 800, 20_000);
            _qualityDraft.Preset = ScreenShareQuality.PresetCustom;
        }
    }

    private void OnCameraBitrateInput(ChangeEventArgs args)
    {
        if (int.TryParse(args.Value?.ToString(), out var bitrate))
        {
            _cameraQualityDraft.BitrateKbps = Math.Clamp(bitrate, 300, 12_000);
        }
    }

    private async Task SaveQualityAsync()
    {
        var previousCodec = _screenQuality.Codec;
        _screenQuality = _qualityDraft.Clone().Normalize();
        _cameraQuality = _cameraQualityDraft.Clone().Normalize();
        var codecChanged = !string.Equals(previousCodec, _screenQuality.Codec, StringComparison.OrdinalIgnoreCase);
        _qualityDraft = _screenQuality.Clone();
        _cameraQualityDraft = _cameraQuality.Clone();
        _showQualityDialog = false;

        try
        {
            var screenJson = JsonSerializer.Serialize(_screenQuality, QualityJsonOptions);
            var cameraJson = JsonSerializer.Serialize(_cameraQuality, QualityJsonOptions);
            await JS.InvokeAsync<bool>("onda.saveScreenQuality", screenJson);
            await JS.InvokeAsync<bool>("onda.saveCameraQuality", cameraJson);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            // The current session still keeps the values in memory.
        }

        var screenApplied = false;
        var cameraApplied = false;
        var failed = false;

        if (_jsModule is not null)
        {
            try
            {
                screenApplied = await _jsModule.InvokeAsync<bool>(
                    "setScreenQuality",
                    ToJsQuality(_screenQuality));
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                failed = true;
            }

            try
            {
                cameraApplied = await _jsModule.InvokeAsync<bool>(
                    "setCameraQuality",
                    ToJsCameraQuality(_cameraQuality));
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                failed = true;
            }
        }

        if (_nativeMedia)
        {
            try
            {
                cameraApplied = await JS.InvokeAsync<bool>(
                    "onda.setNativeCameraQuality",
                    _cameraQuality.Width,
                    _cameraQuality.Height,
                    _cameraQuality.FrameRate,
                    _cameraQuality.BitrateKbps);
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                failed = true;
            }

            try
            {
                var nativeScreenApplied = await JS.InvokeAsync<bool>(
                    "onda.setNativeScreenQuality",
                    _screenQuality.Width,
                    _screenQuality.Height,
                    _screenQuality.FrameRate,
                    _screenQuality.BitrateKbps);
                if (_localScreenOn && !nativeScreenApplied)
                {
                    screenApplied = false;
                }
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                failed = true;
            }
        }

        if (_localScreenOn || _localCameraOn)
        {
            var appliedAll = (!_localScreenOn || screenApplied) &&
                (!_localCameraOn || cameraApplied) &&
                !failed;

            if (appliedAll)
            {
                var message = _localScreenOn && codecChanged
                    ? (_isSfu
                        ? "Ajustes aplicados à transmissão atual. O novo codec será usado no próximo compartilhamento."
                        : "Ajustes aplicados à transmissão atual. O novo codec será usado quando você entrar novamente na sala.")
                    : "Ajustes aplicados à transmissão atual.";

                Toasts.Show(message, ToastKind.Success);
            }
            else
            {
                Toasts.Show(
                    "As preferências foram salvas, mas não puderam ser aplicadas integralmente agora.",
                    ToastKind.Error);
            }

            return;
        }

        Toasts.Show(
            "Preferências de tela e câmera salvas para os próximos compartilhamentos.",
            ToastKind.Success);
    }

    private void CloseNameDialog() => _showNameDialog = false;

    private Task SaveNameAsync()
    {
        if (!Guest.TrySetName(_nameDraft, out var error))
        {
            _nameError = error;
            return Task.CompletedTask;
        }

        if (_joined && _self is not null)
        {
            if (!Rooms.RenameParticipant(Code, Guest.Id, Guest.Name, out var renameError))
            {
                Toasts.Show(renameError ?? "Não foi possível atualizar seu nome.", ToastKind.Error);
                _showNameDialog = false;
                return Task.CompletedTask;
            }
        }

        _showNameDialog = false;
        Toasts.Show("Nome atualizado.", ToastKind.Success);
        return Task.CompletedTask;
    }

    private static string StatusLabel(ParticipantView participant)
    {
        if (participant.Speaking)
        {
            return "Falando agora";
        }

        if (participant.ScreenOn)
        {
            return "Compartilhando a tela";
        }

        if (participant.CameraOn)
        {
            return "Câmera ligada";
        }

        return participant.MicOn ? "Microfone ligado" : "Silenciado";
    }

    private static string PeopleCountLabel(int count) =>
        count == 1 ? "1 pessoa" : $"{count} pessoas";

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        PresenceWatchdog.RestoreRequested -= HandlePresenceRestoreAsync;
        PresenceWatchdog.Detach();
        StopServerPresenceLoop();
        _moderationClockCts?.Cancel();
        _moderationClockCts = null;
        Rooms.RoomChanged -= HandleRoomChanged;
        Rooms.ChatChanged -= HandleChatChanged;
        Rooms.SignalReceived -= HandleSignal;

        var preserveNativeCall = _nativeMedia;
        if (_joined && !preserveNativeCall)
        {
            Rooms.LeaveRoom(Code, Guest.Id);
            _joined = false;
        }

        await DisableRoomExitGuardAsync();
        await ReleaseWakeLockAsync();
        await StopPresenceHeartbeatAsync();

        try
        {
            await JS.InvokeVoidAsync("onda.stopRoomTab");
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException
            or ObjectDisposedException or TaskCanceledException)
        {
            // A marca da aba é opcional.
        }

        if (!preserveNativeCall)
        {
            await StopNativeCallAsync();

            if (_jsModule is not null)
            {
                try
                {
                    await _jsModule.InvokeVoidAsync("disposeRoom");
                }
                catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
                {
                    // The circuit may already be disconnected.
                }
            }
        }

        if (_jsModule is not null)
        {
            try
            {
                await _jsModule.DisposeAsync();
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
            {
                // Ignore teardown failures.
            }
        }

        _dotNetRef?.Dispose();
    }

    private sealed record NativeAudioRouteResponse(List<NativeAudioDeviceView>? Devices);

    private sealed record NotificationSettingsRequest(
        bool JoinSound,
        bool LeaveSound,
        bool MessageSound,
        bool ChatNotifications);

    private sealed record NotificationSettingsView(
        bool JoinSound,
        bool LeaveSound,
        bool MessageSound,
        bool ChatNotifications,
        string? Permission = null);

    private sealed record WebAudioSettings(
        List<AudioDeviceView>? Inputs,
        List<AudioDeviceView>? Outputs,
        string? InputDeviceId,
        string? OutputDeviceId,
        double InputVolume,
        double OutputVolume,
        bool CanSelectOutput,
        bool RnnoiseEnabled = false);

    private sealed record RoomInstallContext(
        bool IsDesktopApp,
        bool IsStandalone,
        bool IsMobile);

    private sealed record TrackCapabilitiesView(
        int MaxWidth,
        int MaxHeight,
        double MaxFrameRate,
        int Width,
        int Height,
        double FrameRate,
        bool Estimated);
}
