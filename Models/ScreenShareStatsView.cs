namespace Onda.Models;

/// <summary>
/// Amostra do encoder de tela exibida no palco para quem transmite. Vem do
/// WebRTC (LiveKit ou mesh) e inclui o motivo de limitação reportado pelo
/// navegador: cpu, bandwidth ou none.
/// </summary>
public sealed class ScreenShareStatsView
{
    public double Fps { get; set; }
    public double Kbps { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string Limitation { get; set; } = "none";
    public double? RttMs { get; set; }
    public double? LossPercent { get; set; }
    public string? Codec { get; set; }
    public int Layers { get; set; }
}
