using Onda.Services;
using Xunit;

namespace Onda.Tests;

public sealed class AttachmentPreviewPolicyTests
{
    [Theory]
    [InlineData("image/png", true)]
    [InlineData("image/jpeg", true)]
    [InlineData("image/gif", true)]
    [InlineData("image/webp", true)]
    [InlineData("image/avif", true)]
    [InlineData("image/bmp", true)]
    [InlineData("audio/mpeg", true)]
    [InlineData("audio/wav", true)]
    [InlineData("audio/ogg", true)]
    [InlineData("video/mp4", true)]
    [InlineData("video/webm", true)]
    [InlineData("application/pdf", true)]
    [InlineData("text/plain", true)]
    [InlineData("text/csv", true)]
    [InlineData("application/json", true)]
    [InlineData("text/markdown", true)]
    [InlineData("image/svg+xml", false)]
    [InlineData("text/html", false)]
    [InlineData("application/zip", false)]
    [InlineData("application/octet-stream", false)]
    public void CanPreviewInline_AllowsOnlySafePreviewTypes(string contentType, bool expected)
    {
        Assert.Equal(expected, AttachmentStore.CanPreviewInline(contentType));
    }

    [Fact]
    public void CanRenderInline_OnlySafeImages()
    {
        Assert.True(AttachmentStore.CanRenderInline("image/png"));
        Assert.True(AttachmentStore.CanRenderInline("image/bmp"));
        Assert.False(AttachmentStore.CanRenderInline("image/svg+xml"));
        Assert.False(AttachmentStore.CanRenderInline("application/pdf"));
        Assert.False(AttachmentStore.CanRenderInline("video/mp4"));
    }

    [Theory]
    [InlineData("text/plain", "text/plain; charset=utf-8")]
    [InlineData("text/csv", "text/plain; charset=utf-8")]
    [InlineData("application/json", "text/plain; charset=utf-8")]
    [InlineData("application/pdf", "application/pdf")]
    [InlineData("video/mp4", "video/mp4")]
    [InlineData("image/png", "image/png")]
    public void GetPreviewContentType_NormalizesTextAndKeepsMedia(string contentType, string expected)
    {
        Assert.Equal(expected, AttachmentStore.GetPreviewContentType(contentType));
    }

    [Theory]
    [InlineData(null, "foto.PNG", "image/png")]
    [InlineData("", "clip.mp4", "video/mp4")]
    [InlineData("application/octet-stream", "documento.pdf", "application/pdf")]
    [InlineData("application/octet-stream", "nota.txt", "text/plain")]
    [InlineData("application/octet-stream", "audio.mp3", "audio/mpeg")]
    [InlineData("application/octet-stream", "arquivo.xyz", "application/octet-stream")]
    [InlineData("video/webm", "outro.bin", "video/webm")]
    public void NormalizeContentType_InfersKnownExtensionsOnlyWhenMissing(
        string? raw,
        string fileName,
        string expected)
    {
        Assert.Equal(expected, AttachmentStore.NormalizeContentType(raw, fileName));
    }

    [Fact]
    public void NormalizeContentType_RejectsInvalidHeaderValues()
    {
        Assert.Equal(
            "application/octet-stream",
            AttachmentStore.NormalizeContentType("video/mp4\r\nX-Test: 1", "a.bin"));
    }
}
