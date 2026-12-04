using Microsoft.Playwright;
using Xunit;

namespace Onda.E2E;

public sealed class ClientAssetsTests(OndaAppFixture app) : IClassFixture<OndaAppFixture>
{
    private static readonly string[] ExpectedApi =
    [
        "copyText",
        "scrollToBottom",
        "focusElement",
        "shareLink",
        "shareRoomLink",
        "reloadPage",
        "readScreenQuality",
        "saveScreenQuality",
        "readCameraQuality",
        "saveCameraQuality",
        "getScreenEstimate",
        "toggleFullscreen",
        "isFirefox",
        "toggleTheme",
        "installPwa",
        "canInstallPwa",
        "isStandalonePwa",
        "getInstallContext",
        "setWakeLock",
        "setPipMode",
        "toggleVideoPip",
        "toggleParticipantPip",
        "updatePipTarget",
        "getMediaFit",
        "setMediaFit",
        "getDeviceFingerprint",
        "startPresenceHeartbeat",
        "stopPresenceHeartbeat",
        "registerRoomTab",
        "stopRoomTab",
        "trapFocus",
        "releaseFocus",
        "registerVisibilityListener",
        "getNotificationSettings",
        "saveNotificationSettings",
        "playRoomSound",
        "showChatNotification",
        "testChatNotification",
        "isNativeMobile",
        "startNativeCall",
        "stopNativeCall",
        "setNativeMic",
        "setNativeCamera",
        "getNativeCamera",
        "getNativeCameraOptions",
        "switchNativeCamera",
        "setNativeCameraTorch",
        "setNativeCameraQuality",
        "startNativeScreenShare",
        "stopNativeScreenShare",
        "getNativeScreenShare",
        "setNativeScreenQuality",
        "getNativeRnnoise",
        "setNativeRnnoise",
        "registerNativeMicListener",
        "getNativeMic",
        "registerExitGuard",
        "setRoomExitGuard",
        "getNativeAudioDevices",
        "selectNativeAudioDevice",
        "getNativeOutputVolume",
        "setNativeOutputVolume"
    ];

    [Fact]
    public async Task SplitClientScripts_ExposeCompleteOndaApi()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchBrowserAsync(playwright);
        var page = await browser.NewPageAsync();
        page.SetDefaultTimeout(15_000);

        var pageErrors = new List<string>();
        var consoleErrors = new List<string>();
        page.PageError += (_, error) => pageErrors.Add(error);
        page.Console += (_, message) =>
        {
            if (string.Equals(message.Type, "error", StringComparison.OrdinalIgnoreCase))
            {
                consoleErrors.Add(message.Text);
            }
        };

        await page.GotoAsync(app.BaseUrl);
        await page.Locator("h1").WaitForAsync();
        await page.WaitForFunctionAsync("() => Boolean(window.onda)");

        var keys = await page.EvaluateAsync<string[]>("() => Object.keys(window.onda)");
        var missing = ExpectedApi.Except(keys, StringComparer.Ordinal).ToArray();
        Assert.Empty(missing);

        var probe = await page.EvaluateAsync<string>(@"() => {
            const settings = JSON.parse(window.onda.getNotificationSettings());
            return JSON.stringify({
                fingerprint: window.onda.getDeviceFingerprint(),
                native: window.onda.isNativeMobile(),
                fit: window.onda.getMediaFit(),
                notifications: Object.keys(settings).sort(),
                theme: document.documentElement.dataset.theme,
                trapFocus: typeof window.onda.trapFocus,
                presence: typeof window.onda.startPresenceHeartbeat
            });
        }");

        Assert.Contains("\"trapFocus\":\"function\"", probe, StringComparison.Ordinal);
        Assert.Contains("\"presence\":\"function\"", probe, StringComparison.Ordinal);
        Assert.Contains("\"native\":false", probe, StringComparison.Ordinal);
        Assert.Contains("\"joinSound\"", probe, StringComparison.Ordinal);
        Assert.Contains("\"leaveSound\"", probe, StringComparison.Ordinal);

        // O toggle de tema prova que o núcleo separado continua inicializando.
        await page.Locator("[data-theme-toggle]").ClickAsync();
        await page.Locator("[data-theme-choice='dark']").ClickAsync();
        await page.WaitForFunctionAsync("() => document.documentElement.dataset.theme === 'dark'");

        await page.Locator("[data-theme-toggle]").ClickAsync();
        await page.Locator("[data-theme-choice='light']").ClickAsync();
        await page.WaitForFunctionAsync("() => document.documentElement.dataset.theme === 'light'");

        Assert.Empty(pageErrors);
        Assert.Empty(consoleErrors);
    }

    private static async Task<IBrowser> LaunchBrowserAsync(IPlaywright playwright)
    {
        try
        {
            return await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Headless = true,
                Channel = "chrome",
                Args = ["--no-sandbox"]
            });
        }
        catch (PlaywrightException)
        {
            return await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Headless = true,
                Args = ["--no-sandbox"]
            });
        }
    }
}
