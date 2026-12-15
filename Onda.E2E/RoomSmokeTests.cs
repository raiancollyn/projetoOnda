using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Microsoft.Playwright;
using Xunit;

namespace Onda.E2E;

public sealed class RoomSmokeTests(OndaAppFixture app) : IClassFixture<OndaAppFixture>
{
    [Fact]
    public async Task CreateRoom_SendChat_AndLeave()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchBrowserAsync(playwright);

        var pageErrors = new List<string>();
        var consoleErrors = new List<string>();
        var page = await NewParticipantAsync(browser, pageErrors, consoleErrors);
        page.SetDefaultTimeout(15_000);

        await page.GotoAsync(app.BaseUrl);
        await CreateRoomAsync(page, "Sala E2E", password: null);
        await WaitForRoomAsync(page);
        for (var attempt = 0; attempt < 40; attempt++)
        {
            var ready = await page.EvaluateAsync<bool>(@"async () => {
                const url = performance.getEntriesByType('resource')
                    .map((entry) => entry.name)
                    .find((name) => /\/js\/webrtc\.[^/]+\.js$/.test(name));
                const module = await import(url || '/js/webrtc.js');
                return module.getDiagnostics().initialized === true;
            }");
            if (ready)
            {
                break;
            }

            if (attempt == 39)
            {
                var body = await page.Locator("body").InnerTextAsync();
                var resources = await page.EvaluateAsync<string[]>(
                    "() => performance.getEntriesByType('resource').map((entry) => entry.name).filter((name) => name.includes('webrtc'))");
                var manual = await page.EvaluateAsync<string>(@"async () => {
                    const url = performance.getEntriesByType('resource')
                        .map((entry) => entry.name)
                        .find((name) => /\/js\/webrtc\.[^/]+\.js$/.test(name));
                    const module = await import(url || '/js/webrtc.js');
                    try {
                        module.initialize({ invokeMethodAsync: () => Promise.resolve() }, 'debug-room', 'debug-guest', {});
                        return 'manual-ok:' + module.getDiagnostics().initialized;
                    } catch (error) {
                        return 'manual-error:' + (error && (error.stack || error.message || String(error)));
                    }
                }");
                var banner = await page.Locator(".stage-banner-error").AllInnerTextsAsync();
                throw new InvalidOperationException(
                    $"mesh não inicializou. url={page.Url} resources=[{string.Join(" | ", resources)}] " +
                    $"banner=[{string.Join(" | ", banner)}] manual=[{manual}] " +
                    $"pageErrors=[{string.Join(" | ", pageErrors)}] " +
                    $"consoleErrors=[{string.Join(" | ", consoleErrors)}] " +
                    $"body={body[..Math.Min(400, body.Length)]}");
            }

            await Task.Delay(250);
        }

        var meshExports = await page.EvaluateAsync<string[]>(@"async () => {
            const url = performance.getEntriesByType('resource')
                .map((entry) => entry.name)
                .find((name) => /\/js\/webrtc\.[^/]+\.js$/.test(name));
            const module = await import(url || '/js/webrtc.js');
            return Object.keys(module).sort();
        }");
        foreach (var expected in new[]
                 {
                     "initialize", "disposeRoom", "toggleMicrophone", "toggleCamera",
                     "switchCamera", "getCameraOptions", "setCameraTorch",
                     "toggleScreenShare", "switchScreenSource", "setScreenAudioEnabled",
                     "getCameraCapabilities", "getScreenCapabilities",
                     "setCameraQuality", "setScreenQuality", "connectPeer", "receiveSignal",
                     "disconnectPeer", "setPeerVolume", "resumeAudioPlayback",
                     "syncMediaElements", "getDiagnostics", "getScreenShareStats"
                 })
        {
            Assert.Contains(expected, meshExports);
        }

        var meshState = await page.EvaluateAsync<string>(@"async () => {
            const url = performance.getEntriesByType('resource')
                .map((entry) => entry.name)
                .find((name) => /\/js\/webrtc\.[^/]+\.js$/.test(name));
            const module = await import(url || '/js/webrtc.js');
            const options = await module.getCameraOptions();
            const cameraCaps = module.getCameraCapabilities();
            const screenCaps = module.getScreenCapabilities();
            module.setPeerVolume('missing-peer', 'voice', 0.4);
            module.syncMediaElements();
            const qualityApplied = await module.setScreenQuality({
                preset: 'balanced', height: 1080, width: 1920,
                frameRate: 30, bitrateKbps: 5000, codec: 'auto', contentMode: 'detail'
            });
            const diagnostics = module.getDiagnostics();
            return JSON.stringify({
                initialized: diagnostics.initialized,
                provider: diagnostics.provider,
                hasLocal: Boolean(diagnostics.local),
                hasMicState: typeof diagnostics.local?.hasMic === 'boolean',
                cameraDevices: Array.isArray(options.devices),
                cameraCaps: Boolean(cameraCaps) && typeof cameraCaps === 'object',
                screenCaps: Boolean(screenCaps) && typeof screenCaps === 'object',
                qualityApplied: Boolean(qualityApplied)
            });
        }");
        Assert.Contains("\"initialized\":true", meshState, StringComparison.Ordinal);
        Assert.Contains("\"provider\":\"mesh\"", meshState, StringComparison.Ordinal);
        Assert.Contains("\"hasLocal\":true", meshState, StringComparison.Ordinal);
        Assert.Contains("\"hasMicState\":true", meshState, StringComparison.Ordinal);
        Assert.Contains("\"cameraDevices\":true", meshState, StringComparison.Ordinal);

        await OpenChatAsync(page);
        await SendChatAsync(page, "Mensagem do teste E2E");
        await page.GetByText("Mensagem do teste E2E").WaitForAsync();

        await LeaveRoomAsync(page);

        Assert.Empty(pageErrors);
        Assert.Empty(consoleErrors);
    }

    [Fact]
    public async Task PasswordRoom_SecondParticipant_JoinsChatsAndLeaves()
    {
        const string roomName = "Sala protegida E2E";
        const string password = "senha-e2e-123";
        const string message = "Oi da segunda pessoa";

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchBrowserAsync(playwright);

        var hostErrors = new List<string>();
        var hostConsoleErrors = new List<string>();
        var guestErrors = new List<string>();
        var guestConsoleErrors = new List<string>();

        var host = await NewParticipantAsync(browser, hostErrors, hostConsoleErrors);
        host.SetDefaultTimeout(15_000);
        await host.GotoAsync(app.BaseUrl);
        await CreateRoomAsync(host, roomName, password);
        await WaitForRoomAsync(host);

        var roomUrl = host.Url;
        Assert.Contains("/sala/", roomUrl, StringComparison.Ordinal);

        var guest = await NewParticipantAsync(browser, guestErrors, guestConsoleErrors);
        guest.SetDefaultTimeout(15_000);
        await guest.GotoAsync(roomUrl);

        // A sala tem senha: o convidado cai no gate antes de entrar.
        var passwordField = guest.Locator(".gate-password");
        await passwordField.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        await passwordField.FillAsync(password);
        await guest.Locator(".gate-submit").ClickAsync();
        await WaitForRoomAsync(guest);

        // O anfitrião vê a presença do segundo participante.
        await ShowPeopleAsync(host);
        await WaitForPeopleCountAsync(host, 2);

        // A mensagem enviada pelo convidado chega ao chat do anfitrião.
        await OpenChatAsync(guest);
        await SendChatAsync(guest, message);
        await OpenChatAsync(host);
        await host.GetByText(message).WaitForAsync();

        // Ao sair, a presença some também para o anfitrião.
        await LeaveRoomAsync(guest);
        await ShowPeopleAsync(host);
        await WaitForPeopleCountAsync(host, 1);

        await LeaveRoomAsync(host);

        Assert.Empty(hostErrors);
        Assert.Empty(guestErrors);
        Assert.Empty(hostConsoleErrors);
        Assert.Empty(guestConsoleErrors);
    }

    [Fact]
    public async Task SharedIp_MultipleParticipants_JoinAndChat()
    {
        const int guestCount = 4;
        const string messagePrefix = "mensagem do participante";

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchBrowserAsync(playwright);

        var hostErrors = new List<string>();
        var hostConsoleErrors = new List<string>();
        var host = await NewParticipantAsync(browser, hostErrors, hostConsoleErrors);
        host.SetDefaultTimeout(15_000);

        var stopwatch = Stopwatch.StartNew();
        await host.GotoAsync(app.BaseUrl);
        await CreateRoomAsync(host, "Sala NAT E2E", password: null);
        await WaitForRoomAsync(host);
        var roomUrl = host.Url;

        // Todos os clientes saem de 127.0.0.1 (mesmo IP/NAT) e usam cookies distintos.
        var guests = new List<IPage>();
        var guestErrors = new List<string>();
        var guestConsoleErrors = new List<string>();
        for (var index = 0; index < guestCount; index++)
        {
            var guest = await NewParticipantAsync(browser, guestErrors, guestConsoleErrors);
            guest.SetDefaultTimeout(15_000);
            await guest.GotoAsync(roomUrl);
            await guest.WaitForFunctionAsync(
                "() => document.querySelector('.room-app') || document.querySelector('.gate-submit')");
            if (await guest.Locator(".gate-submit").IsVisibleAsync())
            {
                await guest.Locator(".gate-submit").ClickAsync();
            }

            await WaitForRoomAsync(guest);
            guests.Add(guest);
        }

        await ShowPeopleAsync(host);
        try
        {
            await WaitForPeopleCountAsync(host, guestCount + 1);
        }
        catch (Exception ex)
        {
            var names = await host.Locator(".people-row").AllInnerTextsAsync();
            var guestInfo = string.Join(" | ", await Task.WhenAll(guests.Select(async guest =>
                $"{guest.Url} app={await guest.Locator(".room-app").CountAsync()} gate={await guest.Locator(".gate-submit").CountAsync()}")));
            throw new InvalidOperationException(
                $"hostRows={names.Count} [{string.Join(", ", names.Select(n => n.Replace('\n', ' ')))}] " +
                $"guests={guestInfo} hostErrors=[{string.Join(" | ", hostErrors)}] guestErrors=[{string.Join(" | ", guestErrors)}]",
                ex);
        }

        for (var index = 0; index < guests.Count; index++)
        {
            await OpenChatAsync(guests[index]);
            await SendChatAsync(guests[index], $"{messagePrefix} {index + 1}");
        }

        await OpenChatAsync(host);
        for (var index = 1; index <= guests.Count; index++)
        {
            await host.GetByText($"{messagePrefix} {index}").WaitForAsync();
        }

        stopwatch.Stop();

        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(90),
            $"O fluxo com {guestCount + 1} clientes levou {stopwatch.Elapsed.TotalSeconds:0.0}s.");
        Assert.Empty(hostErrors);
        Assert.Empty(guestErrors);
        Assert.Empty(hostConsoleErrors);
        Assert.Empty(guestConsoleErrors);
    }

    [Fact]
    public async Task PasswordRoom_WrongPasswordShowsErrorAndAllowsRetry()
    {
        const string password = "senha-e2e-123";

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchBrowserAsync(playwright);

        var hostErrors = new List<string>();
        var hostConsoleErrors = new List<string>();
        var host = await NewParticipantAsync(browser, hostErrors, hostConsoleErrors);
        host.SetDefaultTimeout(15_000);
        await host.GotoAsync(app.BaseUrl);
        await CreateRoomAsync(host, "Sala senha errada E2E", password);
        await WaitForRoomAsync(host);

        var guestErrors = new List<string>();
        var guestConsoleErrors = new List<string>();
        var guest = await NewParticipantAsync(browser, guestErrors, guestConsoleErrors);
        guest.SetDefaultTimeout(15_000);
        await guest.GotoAsync(host.Url);

        var passwordField = guest.Locator(".gate-password");
        await passwordField.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        await passwordField.FillAsync("senha-errada-999");
        await guest.Locator(".gate-submit").ClickAsync();
        await guest.Locator(".gate-error").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        await passwordField.FillAsync(password);
        await guest.Locator(".gate-submit").ClickAsync();
        await WaitForRoomAsync(guest);

        await ShowPeopleAsync(host);
        await WaitForPeopleCountAsync(host, 2);

        Assert.Empty(hostErrors);
        Assert.Empty(guestErrors);
        Assert.Empty(hostConsoleErrors);
        Assert.Empty(guestConsoleErrors);
    }

    [Fact]
    public async Task GuestReconnectsAfterOffline()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchBrowserAsync(playwright);

        var hostErrors = new List<string>();
        var hostConsoleErrors = new List<string>();
        var host = await NewParticipantAsync(browser, hostErrors, hostConsoleErrors);
        host.SetDefaultTimeout(15_000);
        await host.GotoAsync(app.BaseUrl);
        await CreateRoomAsync(host, "Sala reconexão E2E", password: null);
        await WaitForRoomAsync(host);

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
        await ShowPeopleAsync(host);
        await WaitForPeopleCountAsync(host, 2);

        await guest.Context.SetOfflineAsync(true);
        await Task.Delay(1500);
        await guest.Context.SetOfflineAsync(false);

        await guest.WaitForFunctionAsync(
            "() => !document.querySelector('#components-reconnect-modal')?.open",
            null,
            new PageWaitForFunctionOptions { Timeout = 30_000 });
        await WaitForRoomAsync(guest);
        await ShowPeopleAsync(host);
        await WaitForPeopleCountAsync(host, 2);

        Assert.Empty(hostErrors);
        Assert.Empty(guestErrors);
    }

    [Fact]
    public async Task HandoffToken_TransfersSessionToNewBrowser()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchBrowserAsync(playwright);

        var hostErrors = new List<string>();
        var hostConsoleErrors = new List<string>();
        var host = await NewParticipantAsync(browser, hostErrors, hostConsoleErrors);
        host.SetDefaultTimeout(15_000);
        await host.GotoAsync(app.BaseUrl);
        await CreateRoomAsync(host, "Sala handoff E2E", password: "senha-e2e-123");
        await WaitForRoomAsync(host);

        var hostName = (await host.Locator(".people-row .people-name").First.InnerTextAsync())
            .Replace("você", "", StringComparison.Ordinal)
            .Trim();
        Assert.False(string.IsNullOrWhiteSpace(hostName));

        await host.GetByRole(AriaRole.Button, new() { Name = "Configurações da sala" }).ClickAsync();
        var companionHref = await host.Locator("a.room-menu-item[href^='onda://sala/']").GetAttributeAsync("href");
        Assert.NotNull(companionHref);
        var match = System.Text.RegularExpressions.Regex.Match(companionHref!, "handoff=([^&]+)");
        Assert.True(match.Success, $"Link de handoff sem token: {companionHref}");
        var token = Uri.UnescapeDataString(match.Groups[1].Value);
        var code = new Uri(host.Url).Segments[^1].Trim('/');

        var desktopErrors = new List<string>();
        var desktopConsoleErrors = new List<string>();
        var desktop = await NewParticipantAsync(browser, desktopErrors, desktopConsoleErrors);
        desktop.SetDefaultTimeout(15_000);
        await desktop.GotoAsync($"{app.BaseUrl}/sala/{code}?handoff={Uri.EscapeDataString(token)}");
        await WaitForRoomAsync(desktop);

        var desktopName = (await desktop.Locator(".people-row .people-name").First.InnerTextAsync())
            .Replace("você", "", StringComparison.Ordinal)
            .Trim();
        Assert.Equal(hostName, desktopName);
        Assert.Equal(0, await desktop.Locator(".gate-password").CountAsync());

        Assert.Empty(desktopErrors);
        Assert.Empty(desktopConsoleErrors);
    }

    [Fact]
    public async Task OwnerCanKickGuest()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchBrowserAsync(playwright);

        var hostErrors = new List<string>();
        var hostConsoleErrors = new List<string>();
        var host = await NewParticipantAsync(browser, hostErrors, hostConsoleErrors);
        host.SetDefaultTimeout(15_000);
        await host.GotoAsync(app.BaseUrl);
        await CreateRoomAsync(host, "Sala moderação E2E", password: null);
        await WaitForRoomAsync(host);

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
        await ShowPeopleAsync(host);
        await WaitForPeopleCountAsync(host, 2);

        await host.Locator(".people-admin-action").First.ClickAsync();
        var adminDialog = host.Locator(".modal-card");
        await adminDialog.WaitForAsync();
        await adminDialog.GetByRole(AriaRole.Button, new() { Name = "Expulsar" }).ClickAsync();

        var notice = guest.GetByRole(AriaRole.Button, new() { Name = "Voltar ao início" });
        await notice.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = 20_000 });
        await notice.ClickAsync();
        await guest.WaitForURLAsync($"{new Uri(app.BaseUrl).GetLeftPart(UriPartial.Authority)}/", new() { Timeout = 20_000 });

        await ShowPeopleAsync(host);
        await WaitForPeopleCountAsync(host, 1);

        Assert.Empty(hostErrors);
        Assert.Empty(guestErrors);
        Assert.Empty(hostConsoleErrors);
        Assert.Empty(guestConsoleErrors);
    }

    [Fact]
    public async Task OwnerCanTransferOwnership()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchBrowserAsync(playwright);

        var host = await NewParticipantAsync(browser, new List<string>(), new List<string>());
        host.SetDefaultTimeout(15_000);
        await host.GotoAsync(app.BaseUrl);
        await CreateRoomAsync(host, "Sala transferência E2E", password: null);
        await WaitForRoomAsync(host);

        var guest = await NewParticipantAsync(browser, new List<string>(), new List<string>());
        guest.SetDefaultTimeout(15_000);
        await guest.GotoAsync(host.Url);
        await guest.WaitForFunctionAsync(
            "() => document.querySelector('.room-app') || document.querySelector('.gate-submit')");
        if (await guest.Locator(".gate-submit").IsVisibleAsync())
        {
            await guest.Locator(".gate-submit").ClickAsync();
        }

        await WaitForRoomAsync(guest);
        await ShowPeopleAsync(host);
        await WaitForPeopleCountAsync(host, 2);

        await host.Locator(".people-admin-action").First.ClickAsync();
        var adminDialog = host.Locator(".modal-card");
        await adminDialog.WaitForAsync();
        await adminDialog.GetByRole(AriaRole.Button, new() { Name = "Passar administração" }).ClickAsync();
        await host.WaitForFunctionAsync(
            "() => document.querySelectorAll('.people-admin-action').length === 0",
            null,
            new PageWaitForFunctionOptions { Timeout = 10_000 });
        await guest.WaitForFunctionAsync(
            "() => document.querySelectorAll('.people-host').length >= 1",
            null,
            new PageWaitForFunctionOptions { Timeout = 10_000 });
    }

    [Fact]
    public async Task OwnerCanBanGuestAndBlockReentry()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchBrowserAsync(playwright);

        var host = await NewParticipantAsync(browser, new List<string>(), new List<string>());
        host.SetDefaultTimeout(15_000);
        await host.GotoAsync(app.BaseUrl);
        await CreateRoomAsync(host, "Sala banimento E2E", password: null);
        await WaitForRoomAsync(host);

        var guestContext = await browser.NewContextAsync(new BrowserNewContextOptions
        {
            UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) OndaBanTest",
            ViewportSize = new ViewportSize { Width = 800, Height = 600 },
            Locale = "en-US"
        });
        var guest = await guestContext.NewPageAsync();
        guest.SetDefaultTimeout(15_000);
        await guest.GotoAsync(host.Url);
        await guest.WaitForFunctionAsync(
            "() => document.querySelector('.room-app') || document.querySelector('.gate-submit')");
        if (await guest.Locator(".gate-submit").IsVisibleAsync())
        {
            await guest.Locator(".gate-submit").ClickAsync();
        }

        await WaitForRoomAsync(guest);
        await ShowPeopleAsync(host);
        await WaitForPeopleCountAsync(host, 2);

        await host.Locator(".people-admin-action").First.ClickAsync();
        var adminDialog = host.Locator(".modal-card");
        await adminDialog.WaitForAsync();
        await adminDialog.Locator("input[placeholder='Motivo do banimento']").FillAsync("teste de ban");
        await adminDialog.GetByRole(AriaRole.Button, new() { Name = "Banir" }).ClickAsync();

        var notice = guest.GetByRole(AriaRole.Button, new() { Name = "Voltar ao início" });
        await notice.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = 20_000 });
        await notice.ClickAsync();
        await guest.WaitForURLAsync($"{new Uri(app.BaseUrl).GetLeftPart(UriPartial.Authority)}/", new() { Timeout = 20_000 });

        await ShowPeopleAsync(host);
        await WaitForPeopleCountAsync(host, 1);

        await guest.GotoAsync(host.Url);
        await guest.GetByText("Você foi banido").WaitForAsync(new LocatorWaitForOptions { Timeout = 20_000 });
        await guestContext.DisposeAsync();
    }

    [Fact]
    public async Task OwnerCanLockRoomAndMuteAll()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchBrowserAsync(playwright);

        var errors = new List<string>();
        var consoleErrors = new List<string>();
        var host = await NewParticipantAsync(browser, errors, consoleErrors);
        host.SetDefaultTimeout(15_000);
        await host.GotoAsync(app.BaseUrl);
        await CreateRoomAsync(host, "Sala bloqueio E2E", password: null);
        await WaitForRoomAsync(host);
        var roomUrl = host.Url;

        await host.GetByRole(AriaRole.Button, new() { Name = "Configurações da sala" }).ClickAsync();
        await host.Locator(".room-settings-menu").WaitForAsync();
        await host.GetByRole(AriaRole.Menuitem, new() { Name = "Configurações da sala" }).ClickAsync();

        var dialog = host.Locator(".admin-settings-form");
        await dialog.WaitForAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Bloquear" }).ClickAsync();
        await host.Locator(".room-lock-badge").WaitForAsync();

        await dialog.GetByRole(AriaRole.Button, new() { Name = "Silenciar" }).ClickAsync();
        await host.Locator(".modal-close-button").ClickAsync();

        await OpenChatAsync(host);
        await host.GetByText("silenciou todos os microfones").WaitForAsync();

        var guestErrors = new List<string>();
        var guestConsoleErrors = new List<string>();
        var guest = await NewParticipantAsync(browser, guestErrors, guestConsoleErrors);
        guest.SetDefaultTimeout(15_000);
        await guest.GotoAsync(roomUrl);
        await guest.GetByText("A entrada está fechada agora.").WaitForAsync();
        Assert.Equal(0, await guest.Locator(".room-app").CountAsync());

        await LeaveRoomAsync(host);

        Assert.Empty(errors);
        Assert.Empty(guestErrors);
        Assert.Empty(consoleErrors);
        Assert.Empty(guestConsoleErrors);
    }

    [Fact]
    public async Task ChatUploadHandRaiseAndReaction_Work()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchBrowserAsync(playwright);

        var errors = new List<string>();
        var consoleErrors = new List<string>();
        var page = await NewParticipantAsync(browser, errors, consoleErrors);
        page.SetDefaultTimeout(15_000);
        await page.GotoAsync(app.BaseUrl);
        await CreateRoomAsync(page, "Sala recursos E2E", password: null);
        await WaitForRoomAsync(page);

        await OpenChatAsync(page);
        await page.SetInputFilesAsync("[data-chat-file-input]", new FilePayload
        {
            Name = "nota-e2e.txt",
            MimeType = "text/plain",
            Buffer = Encoding.UTF8.GetBytes("anexo e2e")
        });

        var attachment = page.Locator(".chat-attachment-file");
        await attachment.WaitForAsync();
        Assert.Contains("nota-e2e.txt", await attachment.InnerTextAsync());

        var href = await attachment.GetAttributeAsync("href");
        Assert.False(string.IsNullOrWhiteSpace(href));
        await using var response = await page.Context.APIRequest.GetAsync(app.BaseUrl + href);
        Assert.True(response.Ok);
        Assert.Equal("anexo e2e", await response.TextAsync());

        await page.Locator("[data-shortcut='hand']").ClickAsync();
        await ShowPeopleAsync(page);
        await page.Locator(".people-hand").WaitForAsync();
        await page.GetByText("Mão levantada").First.WaitForAsync();

        await page.Locator(".dock-reaction-control").ClickAsync();
        await page.Locator(".dock-reaction").First.ClickAsync();
        await page.Locator(".reaction-float").WaitForAsync();

        await LeaveRoomAsync(page);

        Assert.Empty(errors);
        Assert.Empty(consoleErrors);
    }

    [Fact]
    public async Task QualityDialog_IsCompact_AndDefaultsToMotion()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchBrowserAsync(playwright);

        var errors = new List<string>();
        var consoleErrors = new List<string>();
        var page = await NewParticipantAsync(browser, errors, consoleErrors);
        page.SetDefaultTimeout(15_000);
        await page.GotoAsync(app.BaseUrl);
        await CreateRoomAsync(page, "Sala qualidade E2E", password: null);
        await WaitForRoomAsync(page);

        await page.GetByRole(AriaRole.Button, new() { Name = "Configurações da sala" }).ClickAsync();
        await page.Locator(".room-settings-menu").WaitForAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "Qualidade" }).ClickAsync();

        var dialog = page.Locator(".modal-card");
        await dialog.WaitForAsync();

        async Task WaitSummaryAsync(string expected)
        {
            await page.WaitForFunctionAsync(
                "(expected) => (document.querySelector('[data-quality-summary]')?.innerText || '').includes(expected)",
                expected);
        }

        var summary = dialog.Locator("[data-quality-summary]");
        await WaitSummaryAsync("Movimento e fluidez");
        await WaitSummaryAsync("30 fps · 5 Mbps");

        var toggle = dialog.Locator(".quality-advanced-toggle");
        var advanced = dialog.Locator("#quality-advanced-panel");
        Assert.Equal("false", await toggle.GetAttributeAsync("aria-expanded"));
        Assert.False(await advanced.IsVisibleAsync());

        await toggle.ClickAsync();
        await page.WaitForFunctionAsync(
            "() => document.querySelector('.quality-advanced-toggle')?.getAttribute('aria-expanded') === 'true'");
        await advanced.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });

        // Mudar um controle avançado vira Personalizada e mantém o painel aberto.
        await advanced.Locator("select").Last.SelectOptionAsync("detail");
        await page.WaitForFunctionAsync(
            "() => document.querySelector('.quality-preset-link')?.getAttribute('aria-pressed') === 'true'");
        await WaitSummaryAsync("Texto e nitidez");
        Assert.True(await advanced.IsVisibleAsync());

        // Preset recolhe os avançados e atualiza o resumo.
        await dialog.Locator(".quality-preset-body").ClickAsync();
        await page.WaitForFunctionAsync(
            "() => !document.querySelector('#quality-advanced-panel') || getComputedStyle(document.querySelector('#quality-advanced-panel')).display === 'none'");
        await WaitSummaryAsync("720p · 60 fps · 8 Mbps · H.264 · Movimento e fluidez");

        var hdChip = dialog.Locator(".quality-preset-hd");
        if (await hdChip.IsEnabledAsync())
        {
            await hdChip.ClickAsync();
            await WaitSummaryAsync("1080p · 60 fps · 12 Mbps · H.264");
        }
        else
        {
            // Em telas virtuais 720p o preset HD fica desativado por limite.
            await WaitSummaryAsync("720p · 60 fps · 8 Mbps · H.264");
        }

        await dialog.Locator(".quality-preset-link").ClickAsync();
        await advanced.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        await page.WaitForFunctionAsync(
            "() => document.querySelector('.quality-preset-link')?.getAttribute('aria-pressed') === 'true'");

        await dialog.Locator(".modal-close-button").ClickAsync();
        await LeaveRoomAsync(page);

        Assert.Empty(errors);
        Assert.Empty(consoleErrors);
    }

    [Fact]
    public async Task AttachmentViewer_OpensImageLightbox_ZoomsPansAndClosesInApp()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchBrowserAsync(playwright);

        var errors = new List<string>();
        var consoleErrors = new List<string>();
        var page = await NewParticipantAsync(browser, errors, consoleErrors);
        page.SetDefaultTimeout(15_000);
        await page.GotoAsync(app.BaseUrl);
        await CreateRoomAsync(page, "Sala anexos E2E", password: null);
        await WaitForRoomAsync(page);
        await OpenChatAsync(page);

        await page.SetInputFilesAsync("[data-chat-file-input]", RepositoryFile("docs/screenshots/home-light.png"));

        var imageLink = page.Locator(".chat-attachment-image");
        await imageLink.WaitForAsync();
        Assert.Null(await imageLink.GetAttributeAsync("target"));
        Assert.NotNull(await imageLink.GetAttributeAsync("data-attachment-viewer"));

        await imageLink.ClickAsync();
        var viewer = page.Locator(".attachment-viewer");
        await viewer.WaitForAsync();
        Assert.Equal(1, page.Context.Pages.Count);
        Assert.Contains("home-light.png", await viewer.Locator(".attachment-viewer-title").InnerTextAsync());
        Assert.Contains("/sala/", page.Url);

        var image = viewer.Locator(".attachment-viewer-image");
        await page.WaitForFunctionAsync(
            "() => { const img = document.querySelector('.attachment-viewer-image'); return img && img.complete && img.naturalWidth > 0; }");
        Assert.Contains("inline=1", await image.GetAttributeAsync("src") ?? string.Empty);

        var scale = viewer.Locator(".attachment-viewer-scale");
        Assert.Equal("100%", (await scale.InnerTextAsync()).Trim());
        await viewer.GetByRole(AriaRole.Button, new() { Name = "Aumentar zoom" }).ClickAsync();
        await page.WaitForFunctionAsync(
            "() => document.querySelector('.attachment-viewer-scale')?.textContent?.trim() === '125%'");

        // Arrasta a imagem ampliada e confirma que o translate mudou.
        var canvas = viewer.Locator(".attachment-viewer-canvas");
        var box = await canvas.BoundingBoxAsync();
        Assert.NotNull(box);
        var before = await image.EvaluateAsync<string>("element => element.style.transform");
        var startX = box!.X + box.Width / 2;
        var startY = box.Y + box.Height / 2;
        await page.Mouse.MoveAsync(startX, startY);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(startX + 70, startY + 40, new() { Steps = 4 });
        await page.Mouse.UpAsync();
        var after = await image.EvaluateAsync<string>("element => element.style.transform");
        Assert.NotEqual(before, after);

        await scale.ClickAsync();
        await page.WaitForFunctionAsync(
            "() => document.querySelector('.attachment-viewer-scale')?.textContent?.trim() === '100%'");

        var download = viewer.Locator(".attachment-viewer-download");
        Assert.Equal("home-light.png", await download.GetAttributeAsync("download"));
        Assert.DoesNotContain("inline=1", await download.GetAttributeAsync("href") ?? string.Empty);

        await using (var inlineResponse = await page.Context.APIRequest.GetAsync(
                         app.BaseUrl + await image.GetAttributeAsync("src")))
        {
            Assert.True(inlineResponse.Ok);
            Assert.StartsWith(
                "image/png",
                inlineResponse.Headers.TryGetValue("content-type", out var contentType) ? contentType : string.Empty,
                StringComparison.OrdinalIgnoreCase);
        }

        await page.Keyboard.PressAsync("Escape");
        await viewer.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached });

        // Texto abre com prévia e o endpoint inline responde como text/plain.
        await page.SetInputFilesAsync("[data-chat-file-input]", new FilePayload
        {
            Name = "nota-viewer.txt",
            MimeType = "text/plain",
            Buffer = Encoding.UTF8.GetBytes("conteudo da nota")
        });
        var fileLink = page.Locator(".chat-attachment-file");
        await fileLink.WaitForAsync();
        await fileLink.ClickAsync();

        var textViewer = page.Locator(".attachment-viewer");
        await textViewer.WaitForAsync();
        var preview = textViewer.Locator(".attachment-viewer-text");
        await preview.WaitForAsync();
        Assert.Contains("conteudo da nota", await preview.InnerTextAsync());

        var textUrl = await fileLink.GetAttributeAsync("data-attachment-url");
        await using (var textResponse = await page.Context.APIRequest.GetAsync($"{app.BaseUrl}{textUrl}?inline=1"))
        {
            Assert.True(textResponse.Ok);
            Assert.StartsWith(
                "text/plain",
                textResponse.Headers.TryGetValue("content-type", out var contentType) ? contentType : string.Empty,
                StringComparison.OrdinalIgnoreCase);
            Assert.False(textResponse.Headers.ContainsKey("content-disposition"));
        }

        await page.Keyboard.PressAsync("Escape");
        await textViewer.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached });
        await LeaveRoomAsync(page);

        Assert.Empty(errors);
        Assert.Empty(consoleErrors);
    }

    [Fact]
    public async Task AttachmentViewer_RendersDocxAndSpreadsheetOnTheClient()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchBrowserAsync(playwright);

        var errors = new List<string>();
        var consoleErrors = new List<string>();
        var page = await NewParticipantAsync(browser, errors, consoleErrors);
        page.SetDefaultTimeout(20_000);
        await page.GotoAsync(app.BaseUrl);
        await CreateRoomAsync(page, "Sala documentos E2E", password: null);
        await WaitForRoomAsync(page);
        await OpenChatAsync(page);

        // As bibliotecas só são baixadas quando um documento é aberto.
        Assert.True(await page.EvaluateAsync<bool>(
            "() => typeof window.docx === 'undefined' && typeof window.XLSX === 'undefined'"));

        await page.SetInputFilesAsync("[data-chat-file-input]", new FilePayload
        {
            Name = "contrato.docx",
            MimeType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            Buffer = BuildDocx("Ola DOCX cliente")
        });

        var docxLink = page.Locator(".chat-attachment-file")
            .Filter(new LocatorFilterOptions { HasText = "contrato.docx" });
        await docxLink.WaitForAsync();
        await docxLink.ClickAsync();

        var docxViewer = page.Locator(".attachment-viewer");
        await docxViewer.WaitForAsync();
        Assert.Contains("Documento Word", await docxViewer.Locator(".attachment-viewer-subtitle").InnerTextAsync());
        await page.WaitForFunctionAsync(
            "() => (document.querySelector('.attachment-viewer-docx')?.innerText || '').includes('Ola DOCX cliente')");
        Assert.True(await page.EvaluateAsync<bool>("() => typeof window.docx === 'object'"));

        await page.Keyboard.PressAsync("Escape");
        await docxViewer.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached });

        await page.SetInputFilesAsync("[data-chat-file-input]", new FilePayload
        {
            Name = "planilha.xlsx",
            MimeType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            Buffer = BuildXlsx("Dados", "Produto", "42")
        });

        var sheetLink = page.Locator(".chat-attachment-file")
            .Filter(new LocatorFilterOptions { HasText = "planilha.xlsx" });
        await sheetLink.WaitForAsync();
        await sheetLink.ClickAsync();

        var sheetViewer = page.Locator(".attachment-viewer");
        await sheetViewer.WaitForAsync();
        Assert.Contains("Planilha", await sheetViewer.Locator(".attachment-viewer-subtitle").InnerTextAsync());
        await page.WaitForFunctionAsync(
            "() => (document.querySelector('.attachment-viewer-sheet')?.innerText || '').includes('Produto') && " +
            "(document.querySelector('.attachment-viewer-sheet')?.innerText || '').includes('42')");
        Assert.Equal(1, await sheetViewer.Locator(".attachment-viewer-sheet thead").CountAsync());
        Assert.True(await page.EvaluateAsync<bool>("() => typeof window.XLSX === 'object'"));

        await page.Keyboard.PressAsync("Escape");
        await sheetViewer.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached });
        await LeaveRoomAsync(page);

        Assert.Empty(errors);
        Assert.Empty(consoleErrors);
    }

    private static byte[] BuildZip(params (string Name, string Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = archive.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(content);
            }
        }

        return stream.ToArray();
    }

    private static byte[] BuildDocx(string text) => BuildZip(
        ("[Content_Types].xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
            </Types>
            """),
        ("_rels/.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>
            </Relationships>
            """),
        ("word/document.xml", $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
              <w:body><w:p><w:r><w:t>{text}</w:t></w:r></w:p></w:body>
            </w:document>
            """));

    private static byte[] BuildXlsx(string sheetName, string label, string number) => BuildZip(
        ("[Content_Types].xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
              <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
            </Types>
            """),
        ("_rels/.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
            </Relationships>
            """),
        ("xl/workbook.xml", $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <sheets><sheet name="{sheetName}" sheetId="1" r:id="rId1"/></sheets>
            </workbook>
            """),
        ("xl/_rels/workbook.xml.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
            </Relationships>
            """),
        ("xl/worksheets/sheet1.xml", $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <sheetData>
                <row r="1">
                  <c r="A1" t="inlineStr"><is><t>{label}</t></is></c>
                  <c r="B1"><v>{number}</v></c>
                </row>
              </sheetData>
            </worksheet>
            """));

    private static string RepositoryFile(string relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Onda.csproj")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(
            directory?.FullName ?? throw new InvalidOperationException("Raiz do repositório não encontrada."),
            relativePath);
    }

    private static async Task<IPage> NewParticipantAsync(
        IBrowser browser,
        ICollection<string> pageErrors,
        ICollection<string> consoleErrors)
    {
        // Cada participante usa um contexto próprio para receber outro cookie de convidado.
        var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        page.PageError += (_, error) => pageErrors.Add(error);
        page.Console += (_, consoleMessage) =>
        {
            if (string.Equals(consoleMessage.Type, "error", StringComparison.OrdinalIgnoreCase))
            {
                consoleErrors.Add(consoleMessage.Text);
            }
        };

        return page;
    }

    private static async Task CreateRoomAsync(IPage page, string name, string? password)
    {
        await page.GetByRole(AriaRole.Button, new() { Name = "Criar minha sala" }).ClickAsync();

        var dialog = page.Locator(".modal-card");
        await dialog.WaitForAsync();
        await dialog.Locator("input[type='text']").First.FillAsync(name);

        if (password is not null)
        {
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Com senha" }).ClickAsync();
            await dialog.Locator("input[type='password']").FillAsync(password);
        }

        await dialog.GetByRole(AriaRole.Button, new() { Name = "Criar sala" }).ClickAsync();
    }

    private static async Task WaitForRoomAsync(IPage page)
    {
        await page.WaitForURLAsync("**/sala/**", new() { Timeout = 20_000 });
        await page.Locator(".room-app").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
    }

    private static async Task OpenChatAsync(IPage page)
    {
        await page.GetByRole(AriaRole.Button, new() { Name = "Abrir chat" }).First.ClickAsync();
        await page.Locator("#chat-input").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
    }

    private static async Task ShowPeopleAsync(IPage page)
    {
        // No desktop o painel é fixo e a aba Pessoas já está visível; no mobile
        // (<= 980px) é preciso abrir o painel pelo botão do dock.
        var peopleTab = page.GetByRole(AriaRole.Tab, new() { Name = "Pessoas" });
        if (await peopleTab.IsVisibleAsync())
        {
            await peopleTab.ClickAsync();
            return;
        }

        await page.GetByRole(AriaRole.Button, new() { Name = "Ver pessoas" }).ClickAsync();
    }

    private static async Task SendChatAsync(IPage page, string message)
    {
        var input = page.Locator("#chat-input");
        await input.FillAsync(message);
        await input.PressAsync("Enter");
        await page.Locator(".chat-log").GetByText(message).WaitForAsync();
    }

    private static async Task WaitForPeopleCountAsync(IPage page, int expected)
    {
        await page.WaitForFunctionAsync(
            "(expected) => document.querySelectorAll('.people-row').length === expected",
            expected,
            new PageWaitForFunctionOptions { Timeout = 20_000 });
    }

    private static async Task LeaveRoomAsync(IPage page)
    {
        var origin = new Uri(page.Url).GetLeftPart(UriPartial.Authority);
        await page.Locator(".dock-leave").ClickAsync();
        var dialog = page.Locator(".modal-card");
        await dialog.WaitForAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Sair da sala" }).ClickAsync();
        await page.WaitForURLAsync($"{origin}/", new() { Timeout = 20_000 });
    }

    private static async Task<IBrowser> LaunchBrowserAsync(IPlaywright playwright)
    {
        try
        {
            // Usa o Chrome já instalado na máquina/runner, sem baixar navegador.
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
