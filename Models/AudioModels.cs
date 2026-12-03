namespace Onda.Models;

public sealed record NativeAudioDeviceView(string Id, string Label, bool Selected);

public sealed record AudioDeviceView(string DeviceId, string Label);
