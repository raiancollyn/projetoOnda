using Onda.Models;
using Xunit;

namespace Onda.Tests;

public sealed class ScreenShareQualityTests
{
    [Fact]
    public void GamePreset_Uses720p60WithHighBitrateAndHardwareH264()
    {
        var quality = ScreenShareQuality.ForPreset(ScreenShareQuality.PresetGame);

        Assert.Equal(ScreenShareQuality.PresetGame, quality.Preset);
        Assert.Equal(720, quality.Height);
        Assert.Equal(1280, quality.Width);
        Assert.Equal(60, quality.FrameRate);
        Assert.Equal(8000, quality.BitrateKbps);
        Assert.Equal("h264", quality.Codec);
        Assert.Equal("motion", quality.ContentMode);
        Assert.Contains("Jogo", quality.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void GameHdPreset_Uses1080p60WithTwelveMbps()
    {
        var quality = ScreenShareQuality.ForPreset(ScreenShareQuality.PresetGameHd);

        Assert.Equal(ScreenShareQuality.PresetGameHd, quality.Preset);
        Assert.Equal(1080, quality.Height);
        Assert.Equal(1920, quality.Width);
        Assert.Equal(60, quality.FrameRate);
        Assert.Equal(12000, quality.BitrateKbps);
        Assert.Equal("h264", quality.Codec);
        Assert.Equal("motion", quality.ContentMode);
    }

    [Theory]
    [InlineData("game")]
    [InlineData("game-hd")]
    public void GamePresets_SurviveNormalizeRoundTrip(string preset)
    {
        var original = ScreenShareQuality.ForPreset(preset);
        var clone = original.Clone().Normalize();

        Assert.Equal(preset, clone.Preset);
        Assert.Equal(original.Height, clone.Height);
        Assert.Equal(original.FrameRate, clone.FrameRate);
        Assert.Equal(original.BitrateKbps, clone.BitrateKbps);
        Assert.Equal(original.Codec, clone.Codec);
        Assert.Equal(original.ContentMode, clone.ContentMode);
    }

    [Fact]
    public void UnknownPreset_FallsBackToCustom()
    {
        var quality = new ScreenShareQuality { Preset = "inexistente", Height = 1080 }.Normalize();

        Assert.Equal(ScreenShareQuality.PresetCustom, quality.Preset);
    }
}
