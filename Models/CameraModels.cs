namespace Onda.Models;

public sealed record CameraDeviceView(string DeviceId, string Label, string Facing);

public sealed record CameraOptionsView(
    IReadOnlyList<CameraDeviceView> Devices,
    string ActiveDeviceId,
    string FacingMode,
    bool TorchSupported,
    bool TorchOn);
