using System.Diagnostics;
using System.Net.Http;
using Microsoft.Playwright;
using Xunit;

namespace Onda.E2E;

/// <summary>
/// Handoff real com o Onda Desktop instalado. Roda apenas no Windows e quando
/// ONDA_DESKTOP_EXE aponta para o Onda.exe; não roda no CI Linux.
/// </summary>
public sealed class DesktopHandoffTests(OndaAppFixture app) : IClassFixture<OndaAppFixture>
{
    [DesktopFact]
    public async Task HandoffOpensInstalledDesktopApp()
    {
        if (Process.GetProcessesByName("Onda").Length > 0)
        {
            throw new InvalidOperationException(
                "Feche o Onda Desktop antes de rodar o teste de handoff.");
        }

        var executable = Environment.GetEnvironmentVariable("ONDA_DESKTOP_EXE")!;
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true,
            Channel = "chrome",
            Args = ["--no-sandbox"]
        });

        var host = await browser.NewPageAsync();
        host.SetDefaultTimeout(15_000);
        await host.GotoAsync(app.BaseUrl);
        await host.GetByRole(AriaRole.Button, new() { Name = "Criar minha sala" }).ClickAsync();
        var dialog = host.Locator(".modal-card");
        await dialog.WaitForAsync();
        await dialog.Locator("input[type='text']").First.FillAsync("Sala handoff desktop");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Com senha" }).ClickAsync();
        await dialog.Locator("input[type='password']").FillAsync("senha-handoff-123");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Criar sala" }).ClickAsync();
        await host.WaitForURLAsync("**/sala/**", new() { Timeout = 20_000 });
        await host.Locator(".room-app").WaitForAsync(
            new LocatorWaitForOptions { State = WaitForSelectorState.Visible });

        var hostName = (await host.Locator(".people-row .people-name").First.InnerTextAsync())
            .Replace("você", "", StringComparison.Ordinal)
            .Trim();

        await host.GetByRole(AriaRole.Button, new() { Name = "Configurações da sala" }).ClickAsync();
        var companionHref = await host.Locator("a.room-menu-item[href^='onda://sala/']").GetAttributeAsync("href");
        Assert.NotNull(companionHref);

        var debugPort = GetFreePort();
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        startInfo.ArgumentList.Add($"--remote-debugging-port={debugPort}");
        startInfo.ArgumentList.Add(companionHref);
        startInfo.Environment["ONDA_URL"] = app.BaseUrl;

        using var desktop = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Não foi possível iniciar o Onda Desktop.");

        try
        {
            await WaitForCdpAsync(debugPort);
            await using var desktopBrowser = await playwright.Chromium.ConnectOverCDPAsync(
                $"http://127.0.0.1:{debugPort}");

            IPage? roomPage = null;
            for (var attempt = 0; attempt < 60; attempt++)
            {
                roomPage = desktopBrowser.Contexts
                    .SelectMany(context => context.Pages)
                    .FirstOrDefault(page => page.Url.Contains("/sala/", StringComparison.Ordinal));
                if (roomPage is not null)
                {
                    break;
                }

                await Task.Delay(250);
            }

            Assert.NotNull(roomPage);
            roomPage.SetDefaultTimeout(20_000);
            await roomPage.Locator(".room-app").WaitForAsync(
                new LocatorWaitForOptions { State = WaitForSelectorState.Visible });

            var desktopName = (await roomPage.Locator(".people-row .people-name").First.InnerTextAsync())
                .Replace("você", "", StringComparison.Ordinal)
                .Trim();
            Assert.Equal(hostName, desktopName);
            Assert.Equal(0, await roomPage.Locator(".gate-password").CountAsync());

            await roomPage.GetByRole(AriaRole.Button, new() { Name = "Abrir chat" }).First.ClickAsync();
            var chatInput = roomPage.Locator("#chat-input");
            await chatInput.WaitForAsync();
            await chatInput.FillAsync("Ola do Onda Desktop");
            await chatInput.PressAsync("Enter");
            await roomPage.GetByText("Ola do Onda Desktop").WaitForAsync();
        }
        finally
        {
            if (!desktop.HasExited)
            {
                desktop.Kill(entireProcessTree: true);
                desktop.WaitForExit(5000);
            }

            desktop.Dispose();
        }
    }

    private static async Task WaitForCdpAsync(int port)
    {
        using var client = new HttpClient();
        for (var attempt = 0; attempt < 60; attempt++)
        {
            try
            {
                using var response = await client.GetAsync($"http://127.0.0.1:{port}/json/version");
                if (response.IsSuccessStatusCode)
                {
                    return;
                }
            }
            catch (HttpRequestException)
            {
                // O Electron ainda está abrindo.
            }

            await Task.Delay(250);
        }

        throw new TimeoutException("O Onda Desktop não abriu a porta de depuração.");
    }

    private static int GetFreePort()
    {
        using var listener = new System.Net.Sockets.TcpListener(
            System.Net.IPAddress.Loopback,
            0);
        listener.Start();
        return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    }
}

public sealed class DesktopFactAttribute : FactAttribute
{
    public DesktopFactAttribute()
    {
        var executable = Environment.GetEnvironmentVariable("ONDA_DESKTOP_EXE");
        if (!OperatingSystem.IsWindows())
        {
            Skip = "O teste de handoff desktop só roda no Windows.";
        }
        else if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
        {
            Skip = "Defina ONDA_DESKTOP_EXE apontando para o Onda.exe instalado.";
        }
    }
}
