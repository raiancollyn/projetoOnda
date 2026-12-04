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

}
