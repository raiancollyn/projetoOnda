using Xunit;

namespace Onda.E2E;

/// <summary>
/// Sobe o app apontando para um LiveKit real. O teste é pulado quando
/// ONDA_LIVEKIT_URL não está definido, para não quebrar a suíte local.
/// </summary>
public sealed class OndaLiveKitAppFixture() : OndaAppFixtureBase(
    "LiveKit",
    new Dictionary<string, string>
    {
        ["Media__MaxParticipants"] = "25",
        ["Media__LiveKit__Url"] = LiveKitTestSettings.Url,
        ["Media__LiveKit__ApiKey"] = LiveKitTestSettings.ApiKey,
        ["Media__LiveKit__ApiSecret"] = LiveKitTestSettings.ApiSecret
    });

internal static class LiveKitTestSettings
{
    public const string DefaultUrl = "ws://127.0.0.1:7880";
    public const string DefaultApiKey = "devkey";
    public const string DefaultApiSecret = "devsecret-0123456789abcdef0123456789";

    public static string Url => Environment.GetEnvironmentVariable("ONDA_LIVEKIT_URL") ?? DefaultUrl;
    public static string ApiKey => Environment.GetEnvironmentVariable("ONDA_LIVEKIT_API_KEY") ?? DefaultApiKey;
    public static string ApiSecret => Environment.GetEnvironmentVariable("ONDA_LIVEKIT_API_SECRET") ?? DefaultApiSecret;
    public static bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ONDA_LIVEKIT_URL"));
}
