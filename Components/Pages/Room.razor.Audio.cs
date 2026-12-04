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

}
