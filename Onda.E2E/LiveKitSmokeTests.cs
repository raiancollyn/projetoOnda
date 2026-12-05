using Microsoft.Playwright;
using Xunit;

namespace Onda.E2E;

/// <summary>
/// Caminho de produção (SFU). Só roda com ONDA_LIVEKIT_URL definido; no CI o
/// workflow Testes sobe um serviço LiveKit e exporta essa variável.
/// </summary>
public sealed class LiveKitSmokeTests(OndaLiveKitAppFixture app) : IClassFixture<OndaLiveKitAppFixture>
{
    [LiveKitFact]
    public async Task LiveKitProvider_TwoParticipants_ConnectAndChat()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true,
            Channel = "chrome",
            Args =
            [
                "--no-sandbox",
                "--use-fake-device-for-media-stream",
                "--use-fake-ui-for-media-stream",
                "--auto-select-desktop-capture-source=Entire screen",
                "--autoplay-policy=no-user-gesture-required"
            ]
        });

        var hostErrors = new List<string>();
        var hostConsoleErrors = new List<string>();
        var host = await NewParticipantAsync(browser, hostErrors, hostConsoleErrors);
        host.SetDefaultTimeout(15_000);

        using (var http = new HttpClient { BaseAddress = new Uri(app.BaseUrl) })
        {
            var health = await http.GetStringAsync("/health");
            Assert.Contains("\"mediaProvider\":\"LiveKit\"", health, StringComparison.Ordinal);
        }

        await host.GotoAsync(app.BaseUrl);
        await host.GetByRole(AriaRole.Button, new() { Name = "Criar minha sala" }).ClickAsync();
        var dialog = host.Locator(".modal-card");
        await dialog.WaitForAsync();
        await dialog.Locator("input[type='text']").First.FillAsync("Sala LiveKit E2E");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Criar sala" }).ClickAsync();
        await WaitForRoomAsync(host);

        await WaitForLiveKitAsync(host, connected: true);

        var moduleSmoke = await host.EvaluateAsync<string>(@"async () => {
            const url = performance.getEntriesByType('resource')
                .map((entry) => entry.name)
                .find((name) => /\/js\/livekit-room\.[^/]+\.js$/.test(name));
            const module = await import(url || '/js/livekit-room.js');
            const before = module.getDiagnostics();
            if (!before.local.micOn) {
                await module.toggleMicrophone();
            }
            if (!before.local.cameraOn) {
                await module.toggleCamera();
            }
            if (!before.local.screenOn) {
                await module.toggleScreenShare(true);
            }
            const audio = await module.getAudioSettings();
            const cameras = await module.getCameraOptions();
            module.setAudioInputVolume(0.5);
            module.setAudioOutputVolume(0.5);
            module.setPeerVolume('missing-peer', 'voice', 0.3);
            module.syncMediaElements();
            module.setPipFocus('');
            await module.setCameraQuality({ height: 720, width: 1280, frameRate: 30, bitrateKbps: 1500 });
            await module.setScreenQuality({
                preset: 'balanced', height: 1080, width: 1920,
                frameRate: 30, bitrateKbps: 5000, codec: 'auto', contentMode: 'detail'
            });
            const after = module.getDiagnostics();
            return JSON.stringify({
                micOn: after.local.micOn,
                cameraOn: after.local.cameraOn,
                screenOn: after.local.screenOn,
                audioSettings: Boolean(audio) && typeof audio === 'object',
                cameraOptions: Array.isArray(cameras.devices)
            });
        }");
        Assert.Contains("\"micOn\":true", moduleSmoke, StringComparison.Ordinal);
        Assert.Contains("\"cameraOn\":true", moduleSmoke, StringComparison.Ordinal);
        Assert.Contains("\"screenOn\":true", moduleSmoke, StringComparison.Ordinal);
        Assert.Contains("\"audioSettings\":true", moduleSmoke, StringComparison.Ordinal);
        Assert.Contains("\"cameraOptions\":true", moduleSmoke, StringComparison.Ordinal);

        var guestErrors = new List<string>();
        var guestConsoleErrors = new List<string>();
        var guest = await NewParticipantAsync(browser, guestErrors, guestConsoleErrors);
        guest.SetDefaultTimeout(15_000);
        await guest.GotoAsync(host.Url);
        await guest.WaitForFunctionAsync(
            "() => document.querySelector('.room-app') || document.querySelector('.gate-submit')");
        if (await guest.Locator(".gate-submit").IsVisibleAsync())
        {
            await guest.Locator(".gate-submit").ClickAsync();
        }

        await WaitForRoomAsync(guest);
        await WaitForLiveKitAsync(guest, connected: true);

        await host.GetByRole(AriaRole.Tab, new() { Name = "Pessoas" }).ClickAsync();
        await host.WaitForFunctionAsync(
            "(expected) => document.querySelectorAll('.people-row').length === expected",
            2,
            new PageWaitForFunctionOptions { Timeout = 20_000 });
        await WaitForLiveKitRemoteParticipantAsync(host);

        await guest.GetByRole(AriaRole.Button, new() { Name = "Abrir chat" }).First.ClickAsync();
        var chatInput = guest.Locator("#chat-input");
        await chatInput.WaitForAsync();
        await chatInput.FillAsync("Oi pelo LiveKit");
        await chatInput.PressAsync("Enter");

        await host.GetByRole(AriaRole.Button, new() { Name = "Abrir chat" }).First.ClickAsync();
        await host.GetByText("Oi pelo LiveKit").WaitForAsync();

        Assert.Empty(hostErrors);
        Assert.Empty(guestErrors);
        Assert.Empty(hostConsoleErrors);
        Assert.Empty(guestConsoleErrors);
    }

    private static async Task<IPage> NewParticipantAsync(
        IBrowser browser,
        ICollection<string> pageErrors,
        ICollection<string> consoleErrors)
    {
        var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        page.PageError += (_, error) => pageErrors.Add(error);
        page.Console += (_, message) =>
        {
            if (string.Equals(message.Type, "error", StringComparison.OrdinalIgnoreCase))
            {
                consoleErrors.Add(message.Text);
            }
        };
        return page;
    }

    private static async Task WaitForRoomAsync(IPage page)
    {
        await page.WaitForURLAsync("**/sala/**", new() { Timeout = 20_000 });
        await page.Locator(".room-app").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
    }

    private static async Task WaitForLiveKitAsync(IPage page, bool connected)
    {
        for (var attempt = 0; attempt < 80; attempt++)
        {
            var ready = await page.EvaluateAsync<bool>(@"async () => {
                const url = performance.getEntriesByType('resource')
                    .map((entry) => entry.name)
                    .find((name) => /\/js\/livekit-room\.[^/]+\.js$/.test(name));
                const module = await import(url || '/js/livekit-room.js');
                const diagnostics = module.getDiagnostics();
                return diagnostics.provider === 'livekit' &&
                    diagnostics.initialized === true &&
                    diagnostics.roomState === 'connected';
            }");
            if (ready == connected)
            {
                return;
            }

            await Task.Delay(250);
        }

        var error = await page.EvaluateAsync<string>(@"async () => {
            const url = performance.getEntriesByType('resource')
                .map((entry) => entry.name)
                .find((name) => /\/js\/livekit-room\.[^/]+\.js$/.test(name));
            const module = await import(url || '/js/livekit-room.js');
            return JSON.stringify(module.getDiagnostics());
        }");
        throw new InvalidOperationException($"LiveKit não conectou. diagnostics={error}");
    }

    private static async Task WaitForLiveKitRemoteParticipantAsync(IPage page)
    {
        for (var attempt = 0; attempt < 80; attempt++)
        {
            var ready = await page.EvaluateAsync<bool>(@"async () => {
                const url = performance.getEntriesByType('resource')
                    .map((entry) => entry.name)
                    .find((name) => /\/js\/livekit-room\.[^/]+\.js$/.test(name));
                const module = await import(url || '/js/livekit-room.js');
                const diagnostics = module.getDiagnostics();
                return diagnostics.remoteParticipants.length >= 1;
            }");
            if (ready)
            {
                return;
            }

            await Task.Delay(250);
        }

        throw new InvalidOperationException("O host não viu o participante remoto no LiveKit.");
    }
}
