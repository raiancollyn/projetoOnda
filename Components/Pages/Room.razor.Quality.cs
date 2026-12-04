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

}
