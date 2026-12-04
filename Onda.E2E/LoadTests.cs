using System.Diagnostics;
using Microsoft.Playwright;
using Xunit;

namespace Onda.E2E;

/// <summary>
/// Teste de carga manual contra uma URL externa (produção ou VPS de teste).
/// Não roda no CI por padrão:
///   ONDA_LOAD_URL=https://onda.dpbr.net ONDA_LOAD_CLIENTS=4 dotnet test --filter LoadTest
/// </summary>
public sealed class LoadTests
{
    [LoadTestFact]
    public async Task LoadTest_SharedExternalUrl()
    {
        var baseUrl = Environment.GetEnvironmentVariable("ONDA_LOAD_URL")!;
        var guestCount = int.Parse(Environment.GetEnvironmentVariable("ONDA_LOAD_CLIENTS")!);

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
                "--autoplay-policy=no-user-gesture-required"
            ]
        });

        var stopwatch = Stopwatch.StartNew();
        var host = await NewPageAsync(browser);
        await host.GotoAsync(baseUrl);
        await host.GetByRole(AriaRole.Button, new() { Name = "Criar minha sala" }).ClickAsync();
        var dialog = host.Locator(".modal-card");
        await dialog.WaitForAsync();
        await dialog.Locator("input[type='text']").First.FillAsync($"Carga E2E {DateTime.UtcNow:HHmmss}");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Criar sala" }).ClickAsync();
        await WaitForRoomAsync(host);
        var roomUrl = host.Url;

        var guests = new List<IPage>();
        for (var index = 0; index < guestCount; index++)
        {
            var guest = await NewPageAsync(browser);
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

        await host.GetByRole(AriaRole.Tab, new() { Name = "Pessoas" }).ClickAsync();
        await host.WaitForFunctionAsync(
            "(expected) => document.querySelectorAll('.people-row').length === expected",
            guestCount + 1,
            new PageWaitForFunctionOptions { Timeout = 30_000 });

        for (var index = 0; index < guests.Count; index++)
        {
            var guest = guests[index];
            await guest.GetByRole(AriaRole.Button, new() { Name = "Abrir chat" }).First.ClickAsync();
            var input = guest.Locator("#chat-input");
            await input.WaitForAsync();
            await input.FillAsync($"carga {index + 1}");
            await input.PressAsync("Enter");
        }

        await host.GetByRole(AriaRole.Button, new() { Name = "Abrir chat" }).First.ClickAsync();
        for (var index = 1; index <= guests.Count; index++)
        {
            await host.GetByText($"carga {index}").WaitForAsync();
        }

        stopwatch.Stop();

        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromMinutes(3),
            $"Carga com {guestCount + 1} clientes levou {stopwatch.Elapsed.TotalSeconds:0.0}s.");
    }

    private static async Task<IPage> NewPageAsync(IBrowser browser)
    {
        var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        page.SetDefaultTimeout(20_000);
        return page;
    }

    private static async Task WaitForRoomAsync(IPage page)
    {
        await page.WaitForURLAsync("**/sala/**", new() { Timeout = 30_000 });
        await page.Locator(".room-app").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible });
    }
}
