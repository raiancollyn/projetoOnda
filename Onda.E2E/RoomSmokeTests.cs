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
        await page.GetByRole(AriaRole.Button, new() { Name = "Criar minha sala" }).ClickAsync();

        var dialog = page.Locator(".modal-card");
        await dialog.WaitForAsync();
        await dialog.Locator("input[type='text']").First.FillAsync("Sala E2E");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Criar sala" }).ClickAsync();

        await page.WaitForURLAsync("**/sala/**", new() { Timeout = 20_000 });
        await page.Locator(".room-app").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });

        await page.GetByRole(AriaRole.Button, new() { Name = "Abrir chat" }).First.ClickAsync();
        var chatInput = page.Locator("#chat-input");
        await chatInput.WaitForAsync();
        await chatInput.FillAsync("Mensagem do teste E2E");
        await chatInput.PressAsync("Enter");
        await page.GetByText("Mensagem do teste E2E").WaitForAsync();

        await page.Locator(".dock-leave").ClickAsync();
        var leaveDialog = page.Locator(".modal-card");
        await leaveDialog.WaitForAsync();
        await leaveDialog.GetByRole(AriaRole.Button, new() { Name = "Sair da sala" }).ClickAsync();
        await page.WaitForURLAsync($"{app.BaseUrl}/", new() { Timeout = 20_000 });

        Assert.Empty(pageErrors);
        Assert.Empty(consoleErrors);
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
