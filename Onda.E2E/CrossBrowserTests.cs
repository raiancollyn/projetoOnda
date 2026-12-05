using Microsoft.Playwright;
using Xunit;

namespace Onda.E2E;

/// <summary>
/// Smoke cross-browser do fluxo principal. O Chromium usa o Chrome instalado;
/// Firefox e WebKit usam os navegadores baixados pelo Playwright.
/// </summary>
public sealed class CrossBrowserTests(OndaAppFixture app) : IClassFixture<OndaAppFixture>
{
    public static IEnumerable<object[]> Browsers()
    {
        yield return ["chromium"];

        if (string.Equals(
                Environment.GetEnvironmentVariable("ONDA_E2E_CROSS_BROWSER"),
                "1",
                StringComparison.Ordinal))
        {
            yield return ["firefox"];
            yield return ["webkit"];
        }
    }

    [Theory]
    [MemberData(nameof(Browsers))]
    public async Task CoreRoomFlow_WorksInBrowser(string browserName)
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright, browserName);
        var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        page.SetDefaultTimeout(20_000);

        var pageErrors = new List<string>();
        page.PageError += (_, error) => pageErrors.Add(error);

        await page.GotoAsync(app.BaseUrl);
        await page.Locator("h1").WaitForAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Criar minha sala" }).ClickAsync();
        var dialog = page.Locator(".modal-card");
        await dialog.WaitForAsync();
        await dialog.Locator("input[type='text']").First.FillAsync($"Sala {browserName}");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Criar sala" }).ClickAsync();

        await page.WaitForURLAsync("**/sala/**", new() { Timeout = 20_000 });
        await page.Locator(".room-app").WaitForAsync(
            new LocatorWaitForOptions { State = WaitForSelectorState.Visible });

        await page.GetByRole(AriaRole.Button, new() { Name = "Abrir chat" }).First.ClickAsync();
        var input = page.Locator("#chat-input");
        await input.WaitForAsync();
        await input.FillAsync($"Olá do {browserName}");
        await input.PressAsync("Enter");
        await page.GetByText($"Olá do {browserName}").WaitForAsync();

        await page.Locator(".dock-leave").ClickAsync();
        var leave = page.Locator(".modal-card");
        await leave.WaitForAsync();
        await leave.GetByRole(AriaRole.Button, new() { Name = "Sair da sala" }).ClickAsync();
        await page.WaitForURLAsync($"{new Uri(app.BaseUrl).GetLeftPart(UriPartial.Authority)}/", new() { Timeout = 20_000 });

        Assert.Empty(pageErrors);
    }

    private static async Task<IBrowser> LaunchAsync(IPlaywright playwright, string browserName) =>
        browserName switch
        {
            "firefox" => await playwright.Firefox.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Headless = true
            }),
            "webkit" => await playwright.Webkit.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Headless = true
            }),
            _ => await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Headless = true,
                Channel = "chrome",
                Args = ["--no-sandbox"]
            })
        };
}
