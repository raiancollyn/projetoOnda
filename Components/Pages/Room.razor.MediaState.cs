using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using Onda.Models;
using Onda.Services;
using Onda.Components.Shared;

namespace Onda.Components.Pages;

public partial class Room
{    private async Task InitializeInteropAsync()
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
        var previousHands = initial || _room is null
            ? null
            : _room.Participants
                .Where(p => p.HandRaised)
                .Select(p => p.Id)
                .ToHashSet(StringComparer.Ordinal);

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
            var joined = room.Participants
                .Where(p => p.Id != Guest.Id && !previousIds.Contains(p.Id))
                .ToArray();
            var left = previousIds
                .Where(id => id != Guest.Id && !currentIds.Contains(id))
                .ToArray();

            if (joined.Length > 0)
            {
                PlayRoomSound("join");
                Announce(joined.Length == 1
                    ? $"{joined[0].Name} entrou na sala."
                    : $"{joined.Length} pessoas entraram na sala.");
            }

            if (left.Length > 0)
            {
                PlayRoomSound("leave");
                Announce(left.Length == 1
                    ? $"{left[0]} saiu da sala."
                    : $"{left.Length} pessoas saíram da sala.");
            }

            var raised = room.Participants
                .Where(p => p.HandRaised && p.Id != Guest.Id &&
                            previousHands?.Contains(p.Id) != true)
                .ToArray();
            if (raised.Length > 0)
            {
                Announce(raised.Length == 1
                    ? $"{raised[0].Name} levantou a mão."
                    : $"{raised.Length} pessoas levantaram a mão.");
            }
        }

        _ = ApplyMuteAllIfNeededAsync();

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
            _showSelfScreenPreview = false;
        }

        else if (!wasScreenOn || (!hadScreenAudio && screenWithAudio))
        {
            _localScreenAudioEnabled = screenWithAudio;
        }

        if (_joined && screenOn)
        {
            StartScreenStatsLoop();
        }
        else
        {
            StopScreenStatsLoop();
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

}
