using System.Diagnostics;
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
    public async Task SharedIp_MultipleParticipants_JoinChatAndLeave()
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
