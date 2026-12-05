using System.Text;
using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;
using Xunit;

namespace Onda.E2E;

public sealed class AccessibilityTests(OndaAppFixture app) : IClassFixture<OndaAppFixture>
{
    [Fact]
    public async Task Home_HasNoAxeViolations()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchBrowserAsync(playwright);
        var page = await browser.NewPageAsync();
        page.SetDefaultTimeout(15_000);

        await page.GotoAsync(app.BaseUrl);
        await page.Locator("h1").WaitForAsync();
        await AssertNoViolationsAsync(page, "home");

        await page.GetByRole(AriaRole.Button, new() { Name = "Criar minha sala" }).ClickAsync();
        var dialog = await WaitForModalAsync(page);
        await AssertNoViolationsAsync(page, "home-create-dialog");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Cancelar" }).ClickAsync();
    }

    [Fact]
    public async Task Room_HasNoAxeViolations()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchBrowserAsync(playwright);
        var page = await browser.NewPageAsync();
        page.SetDefaultTimeout(15_000);

        await page.GotoAsync(app.BaseUrl);
        await CreateRoomAsync(page, "Sala acessível");
        await WaitForRoomAsync(page);
        await page.WaitForFunctionAsync("() => document.querySelectorAll('.people-row').length >= 1");
        await AssertNoViolationsAsync(page, "room-people");

        await page.GetByRole(AriaRole.Button, new() { Name = "Abrir chat" }).First.ClickAsync();
        await page.Locator("#chat-input").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        await AssertNoViolationsAsync(page, "room-chat");

        await page.Locator(".person-card").First.ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Ver grade" }).WaitForAsync();
        await AssertNoViolationsAsync(page, "room-spotlight");

        await page.Locator(".dock-leave").ClickAsync();
        var leaveDialog = await WaitForModalAsync(page);
        await AssertNoViolationsAsync(page, "room-leave-dialog");
        await leaveDialog.GetByRole(AriaRole.Button, new() { Name = "Sair da sala" }).ClickAsync();
        await page.WaitForURLAsync($"{new Uri(app.BaseUrl).GetLeftPart(UriPartial.Authority)}/", new() { Timeout = 20_000 });
    }

    [Fact]
    public async Task DarkTheme_HomeAndRoom_HaveNoAxeViolations()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchBrowserAsync(playwright);
        var context = await browser.NewContextAsync();
        await context.AddInitScriptAsync("localStorage.setItem('onda.theme', 'dark')");
        var page = await context.NewPageAsync();
        page.SetDefaultTimeout(15_000);

        await page.GotoAsync(app.BaseUrl);
        await page.Locator("h1").WaitForAsync();
        Assert.Equal("dark", await page.EvaluateAsync<string>("document.documentElement.dataset.theme"));
        await AssertNoViolationsAsync(page, "dark-home");

        await CreateRoomAsync(page, "Sala escura acessível");
        await WaitForRoomAsync(page);
        await page.WaitForFunctionAsync("() => document.querySelectorAll('.people-row').length >= 1");
        await AssertNoViolationsAsync(page, "dark-room-people");

        await page.GetByRole(AriaRole.Button, new() { Name = "Abrir chat" }).First.ClickAsync();
        await page.Locator("#chat-input").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        await AssertNoViolationsAsync(page, "dark-room-chat");
    }

    [Fact]
    public async Task PasswordGate_HasNoAxeViolations()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchBrowserAsync(playwright);

        var host = await browser.NewPageAsync();
        host.SetDefaultTimeout(15_000);
        await host.GotoAsync(app.BaseUrl);
        await CreateRoomAsync(host, "Sala com senha acessível", password: "senha-e2e-123");
        await WaitForRoomAsync(host);

        var guest = await browser.NewPageAsync();
        guest.SetDefaultTimeout(15_000);
        await guest.GotoAsync(host.Url);

        await guest.Locator(".gate-password").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        await AssertNoViolationsAsync(guest, "password-gate");
    }

    [Fact]
    public async Task OwnerDialogs_HaveNoAxeViolations()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchBrowserAsync(playwright);
        var page = await browser.NewPageAsync();
        page.SetDefaultTimeout(15_000);

        await page.GotoAsync(app.BaseUrl);
        await CreateRoomAsync(page, "Sala diálogos acessíveis");
        await WaitForRoomAsync(page);

        await OpenSettingsMenuAsync(page);
        await AssertNoViolationsAsync(page, "room-settings-menu");

        await page.GetByRole(AriaRole.Menuitem, new() { Name = "Qualidade" }).ClickAsync();
        var quality = await WaitForModalAsync(page);
        await AssertNoViolationsAsync(page, "room-quality-dialog");
        await quality.Locator(".modal-close-button").ClickAsync();

        await OpenSettingsMenuAsync(page);
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "Notificações" }).ClickAsync();
        var notifications = await WaitForModalAsync(page);
        await AssertNoViolationsAsync(page, "room-notifications-dialog");
        await notifications.Locator(".modal-close-button").ClickAsync();

        await OpenSettingsMenuAsync(page);
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "Banimentos" }).ClickAsync();
        var bans = await WaitForModalAsync(page);
        await AssertNoViolationsAsync(page, "room-bans-dialog");
        await bans.Locator(".modal-close-button").ClickAsync();

        await OpenSettingsMenuAsync(page);
        await page.GetByRole(AriaRole.Menuitem, new() { Name = "Configurações da sala" }).Last.ClickAsync();
        var settings = await WaitForModalAsync(page);
        await AssertNoViolationsAsync(page, "room-settings-dialog");
        await settings.Locator(".modal-close-button").ClickAsync();
    }

    [Fact]
    public async Task AdminDialog_HasNoAxeViolations()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchBrowserAsync(playwright);

        var host = await browser.NewPageAsync();
        host.SetDefaultTimeout(15_000);
        await host.GotoAsync(app.BaseUrl);
        await CreateRoomAsync(host, "Sala admin acessível");
        await WaitForRoomAsync(host);

        var guest = await browser.NewPageAsync();
        guest.SetDefaultTimeout(15_000);
        await guest.GotoAsync(host.Url);
        await guest.WaitForFunctionAsync(
            "() => document.querySelector('.room-app') || document.querySelector('.gate-submit')");
        if (await guest.Locator(".gate-submit").IsVisibleAsync())
        {
            await guest.Locator(".gate-submit").ClickAsync();
        }

        await WaitForRoomAsync(guest);
        await host.WaitForFunctionAsync(
            "(expected) => document.querySelectorAll('.people-row').length === expected",
            2,
            new PageWaitForFunctionOptions { Timeout = 20_000 });

        await host.Locator(".people-admin-action").First.ClickAsync();
        var dialog = await WaitForModalAsync(host);
        await AssertNoViolationsAsync(host, "room-admin-dialog");
        await dialog.Locator(".modal-close-button").ClickAsync();
    }

    private static async Task OpenSettingsMenuAsync(IPage page)
    {
        await page.GetByRole(AriaRole.Button, new() { Name = "Configurações da sala" }).First.ClickAsync();
        await page.Locator(".room-settings-menu").WaitForAsync(
            new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
    }

    private static async Task AssertNoViolationsAsync(IPage page, string label)
    {
        // Animações em andamento mudam a cor composta e geram falso positivo de contraste.
        await page.AddStyleTagAsync(new()
        {
            Content = "*, *::before, *::after { animation: none !important; transition: none !important; }"
        });

        var results = await page.RunAxe();
        var violations = results.Violations.ToList();
        if (violations.Count == 0)
        {
            return;
        }

        var report = $"[{label}]\n{FormatViolations(violations)}";
        File.WriteAllText(
            Path.Combine(Path.GetTempPath(), $"onda-axe-{label}.txt"),
            report);
        Assert.Fail(report);
    }

    private static string FormatViolations(IEnumerable<AxeResultItem> violations)
    {
        var builder = new StringBuilder();
        foreach (var violation in violations)
        {
            builder.AppendLine($"{violation.Id} [{violation.Impact}] {violation.Help}");
            builder.AppendLine($"  {violation.HelpUrl}");
            foreach (var node in violation.Nodes)
            {
                builder.AppendLine($"  target: {node.Target}");
                builder.AppendLine($"  html: {node.Html}");
            }
        }

        return builder.ToString();
    }

    private static async Task CreateRoomAsync(IPage page, string name, string? password = null)
    {
        await page.GetByRole(AriaRole.Button, new() { Name = "Criar minha sala" }).ClickAsync();
        var dialog = await WaitForModalAsync(page);
        await dialog.Locator("input[type='text']").First.FillAsync(name);

        if (password is not null)
        {
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Com senha" }).ClickAsync();
            await dialog.Locator("input[type='password']").FillAsync(password);
        }

        await dialog.GetByRole(AriaRole.Button, new() { Name = "Criar sala" }).ClickAsync();
    }

    private static async Task<ILocator> WaitForModalAsync(IPage page)
    {
        var dialog = page.Locator(".modal-card");
        await dialog.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
        return dialog;
    }

    private static async Task WaitForRoomAsync(IPage page)
    {
        await page.WaitForURLAsync("**/sala/**", new() { Timeout = 20_000 });
        await page.Locator(".room-app").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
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
