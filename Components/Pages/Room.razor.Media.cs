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

}
