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
