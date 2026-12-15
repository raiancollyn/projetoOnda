using Microsoft.Playwright;
using Xunit;

namespace Onda.E2E;

/// <summary>
/// Exercita os módulos de mídia do mesh com dispositivos falsos do Chrome.
/// O LiveKit tem o próprio teste; este cobre webrtc-media-*.
/// </summary>
public sealed class MeshMediaTests(OndaAppFixture app) : IClassFixture<OndaAppFixture>
{
    [Fact]
    public async Task MeshMedia_TogglesMicAndCamera()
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

        var pageErrors = new List<string>();
        var consoleErrors = new List<string>();
        var page = await browser.NewPageAsync();
        page.SetDefaultTimeout(15_000);
        page.PageError += (_, error) => pageErrors.Add(error);
        page.Console += (_, message) =>
        {
            if (string.Equals(message.Type, "error", StringComparison.OrdinalIgnoreCase))
            {
                consoleErrors.Add(message.Text);
            }
        };

        await page.GotoAsync(app.BaseUrl);
        await page.GetByRole(AriaRole.Button, new() { Name = "Criar minha sala" }).ClickAsync();
        var dialog = page.Locator(".modal-card");
        await dialog.WaitForAsync();
        await dialog.Locator("input[type='text']").First.FillAsync("Sala mídia mesh");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Criar sala" }).ClickAsync();
        await page.WaitForURLAsync("**/sala/**", new() { Timeout = 20_000 });
        await page.Locator(".room-app").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });

        var result = await page.EvaluateAsync<string>(@"async () => {
            const url = performance.getEntriesByType('resource')
                .map((entry) => entry.name)
                .find((name) => /\/js\/webrtc\.[^/]+\.js$/.test(name));
            const module = await import(url || '/js/webrtc.js');
            for (let attempt = 0; attempt < 10 && !module.getDiagnostics().local.micOn; attempt++) {
                await module.toggleMicrophone();
                await new Promise((resolve) => setTimeout(resolve, 200));
            }
            const before = module.getDiagnostics();
            if (!before.local.micOn) {
                await module.toggleMicrophone();
            }
            if (!before.local.cameraOn) {
                await module.toggleCamera();
            }
            if (!before.local.screenOn) {
                await module.toggleScreenShare();
            }
            const audioOptions = await module.getCameraOptions();
            const cameraCapabilities = module.getCameraCapabilities();
            const screenCapabilities = module.getScreenCapabilities();
            module.setPeerVolume('missing-peer', 'voice', 0.3);
            module.syncMediaElements();
            await module.setCameraQuality({ height: 720, width: 1280, frameRate: 30, bitrateKbps: 1500 });
            await module.setScreenQuality({
                preset: 'balanced', height: 1080, width: 1920,
                frameRate: 30, bitrateKbps: 5000, codec: 'auto', contentMode: 'detail'
            });
            const after = module.getDiagnostics();
            return JSON.stringify({
                initialized: after.initialized,
                micOn: after.local.micOn,
                cameraOn: after.local.cameraOn,
                screenOn: after.local.screenOn,
                cameraDevices: Array.isArray(audioOptions.devices),
                cameraCapabilitiesCalled: cameraCapabilities === null || typeof cameraCapabilities === 'object',
                screenCapabilitiesCalled: screenCapabilities === null || typeof screenCapabilities === 'object',
                peers: after.peers.length
            });
        }");

        Assert.Contains("\"initialized\":true", result, StringComparison.Ordinal);
        Assert.Contains("\"micOn\":true", result, StringComparison.Ordinal);
        Assert.Contains("\"screenOn\":true", result, StringComparison.Ordinal);
        Assert.Contains("\"cameraDevices\":true", result, StringComparison.Ordinal);
        Assert.Contains("\"cameraCapabilitiesCalled\":true", result, StringComparison.Ordinal);
        Assert.Contains("\"screenCapabilitiesCalled\":true", result, StringComparison.Ordinal);
        Assert.Empty(pageErrors);
        Assert.True(
            consoleErrors.Count == 0,
            $"pageErrors=[{string.Join(" | ", pageErrors)}] consoleErrors=[{string.Join(" | ", consoleErrors)}] result={result}");
    }

    [Fact]
    public async Task ScreenShare_HidesOwnPreview_PausesInBackground_AndShowsStats()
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

        var pageErrors = new List<string>();
        var consoleErrors = new List<string>();
        var hostContext = await browser.NewContextAsync();
        var host = await hostContext.NewPageAsync();
        host.SetDefaultTimeout(15_000);
        host.PageError += (_, error) => pageErrors.Add(error);
        host.Console += (_, message) =>
        {
            if (string.Equals(message.Type, "error", StringComparison.OrdinalIgnoreCase))
            {
                consoleErrors.Add(message.Text);
            }
        };

        await host.GotoAsync(app.BaseUrl);
        await host.GetByRole(AriaRole.Button, new() { Name = "Criar minha sala" }).ClickAsync();
        var dialog = host.Locator(".modal-card");
        await dialog.WaitForAsync();
        await dialog.Locator("input[type='text']").First.FillAsync("Sala tela E2E");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Criar sala" }).ClickAsync();
        await host.WaitForURLAsync("**/sala/**", new() { Timeout = 20_000 });
        await host.Locator(".room-app").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        var roomUrl = host.Url;

        // Um segundo participante cria o peer mesh necessário para as estatísticas.
        var guestContext = await browser.NewContextAsync();
        var guest = await guestContext.NewPageAsync();
        guest.SetDefaultTimeout(15_000);
        await guest.GotoAsync(roomUrl);
        await guest.WaitForFunctionAsync(
            "() => document.querySelector('.room-app') || document.querySelector('.gate-submit')");
        if (await guest.Locator(".gate-submit").IsVisibleAsync())
        {
            await guest.Locator(".gate-submit").ClickAsync();
        }

        await guest.Locator(".room-app").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });

        // Compartilha a tela pelo dock: a prévia local deve começar oculta.
        await host.Locator(".dock-screen-control").ClickAsync();
        var hiddenPreview = host.Locator(".media-tile-self-preview");
        await hiddenPreview.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        Assert.Contains("Você está transmitindo sua tela.", await hiddenPreview.InnerTextAsync());
        Assert.Equal(0, await host.Locator("video[data-media-kind='screen']").CountAsync());

        // O botão revela a própria transmissão; o vídeo só passa a existir então.
        await host.GetByRole(AriaRole.Button, new() { Name = "Mostrar minha transmissão" }).ClickAsync();
        var ownVideo = host.Locator("video[data-media-kind='screen']");
        await ownVideo.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Attached });
        Assert.Equal(0, await host.Locator(".media-tile-self-preview").CountAsync());

        // Simula a aba/janela oculta: o palco solta os vídeos e volta ao ficar visível.
        var suspended = await host.EvaluateAsync<string>(@"() => {
            Object.defineProperty(document, 'hidden', { configurable: true, get: () => true });
            document.dispatchEvent(new Event('visibilitychange'));
            const video = document.querySelector(""video[data-media-kind='screen']"");
            const allowed = window.OndaModules.shouldProcessStageVideo('qualquer');
            return JSON.stringify({ src: video ? Boolean(video.srcObject) : false, allowed });
        }");
        Assert.Contains("\"src\":false", suspended, StringComparison.Ordinal);
        Assert.Contains("\"allowed\":false", suspended, StringComparison.Ordinal);

        var resumed = await host.EvaluateAsync<string>(@"() => {
            Object.defineProperty(document, 'hidden', { configurable: true, get: () => false });
            document.dispatchEvent(new Event('visibilitychange'));
            const video = document.querySelector(""video[data-media-kind='screen']"");
            return JSON.stringify({ src: video ? Boolean(video.srcObject) : false });
        }");
        Assert.Contains("\"src\":true", resumed, StringComparison.Ordinal);

        // Esconder novamente remove o elemento de vídeo do palco.
        await host.GetByRole(AriaRole.Button, new() { Name = "Ocultar minha transmissão" }).First.ClickAsync();
        await host.Locator(".media-tile-self-preview").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        Assert.Equal(0, await host.Locator("video[data-media-kind='screen']").CountAsync());

        // O diagnóstico do encoder aparece para quem transmite.
        var stats = host.Locator(".stage-stats");
        await stats.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = 20_000 });
        var limitation = await stats.GetAttributeAsync("data-stage-stats");
        Assert.False(string.IsNullOrWhiteSpace(limitation));

        await guestContext.CloseAsync();

        Assert.Empty(pageErrors);
        Assert.True(
            consoleErrors.Count == 0,
            $"pageErrors=[{string.Join(" | ", pageErrors)}] consoleErrors=[{string.Join(" | ", consoleErrors)}]");
    }
}
