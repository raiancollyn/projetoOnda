using System.Diagnostics;
using Microsoft.Playwright;
using Xunit;

namespace Onda.E2E;

/// <summary>
/// Handoff real para o APK Android instalado num device/emulador autorizado.
/// Requer ONDA_ANDROID_SERIAL e adb; roda contra a produção, pois o APK aponta
/// para https://onda.dpbr.net.
/// </summary>
public sealed class AndroidHandoffTests
{
    [AndroidFact]
    public async Task HandoffOpensRoomInAndroidApp()
    {
        var serial = Environment.GetEnvironmentVariable("ONDA_ANDROID_SERIAL")!;
        var adb = AndroidFactAttribute.ResolveAdb();
        const string package = "net.dpbr.onda";
        const string roomName = "Sala Android handoff";

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true,
            Channel = "chrome",
            Args = ["--no-sandbox"]
        });

        var host = await browser.NewPageAsync();
        host.SetDefaultTimeout(20_000);
        await host.GotoAsync("https://onda.dpbr.net");
        await host.GetByRole(AriaRole.Button, new() { Name = "Criar minha sala" }).ClickAsync();
        var dialog = host.Locator(".modal-card");
        await dialog.WaitForAsync();
        await dialog.Locator("input[type='text']").First.FillAsync(roomName);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Com senha" }).ClickAsync();
        await dialog.Locator("input[type='password']").FillAsync("senha-android-123");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Criar sala" }).ClickAsync();
        await host.WaitForURLAsync("**/sala/**", new() { Timeout = 25_000 });
        await host.Locator(".room-app").WaitForAsync(
            new LocatorWaitForOptions { State = WaitForSelectorState.Visible });

        await host.GetByRole(AriaRole.Button, new() { Name = "Configurações da sala" }).ClickAsync();
        var handoff = await host.Locator("a.room-menu-item[href^='onda://sala/']").GetAttributeAsync("href");
        Assert.False(string.IsNullOrWhiteSpace(handoff));

        try
        {
            await AdbAsync(adb, serial, "shell", "am", "force-stop", package);
            var start = await AdbAsync(
                adb,
                serial,
                "shell",
                "am",
                "start",
                "-a",
                "android.intent.action.VIEW",
                "-d",
                handoff!,
                package);
            Assert.Contains("Starting:", start, StringComparison.OrdinalIgnoreCase);

            string? window = null;
            for (var attempt = 0; attempt < 60; attempt++)
            {
                await Task.Delay(500);
                await AdbAsync(adb, serial, "shell", "uiautomator", "dump", "/sdcard/window.xml");
                window = await AdbAsync(adb, serial, "exec-out", "cat", "/sdcard/window.xml");
                if (window.Contains(roomName, StringComparison.Ordinal))
                {
                    break;
                }
            }

            Assert.Contains(roomName, window, StringComparison.Ordinal);
            Assert.DoesNotContain("Qual é a senha", window, StringComparison.Ordinal);
        }
        finally
        {
            await AdbAsync(adb, serial, "shell", "am", "force-stop", package);
        }
    }

    private static async Task<string> AdbAsync(string adb, string serial, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(adb)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-s");
        startInfo.ArgumentList.Add(serial);
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Não foi possível executar o adb.");
        var output = await process.StandardOutput.ReadToEndAsync();
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return string.IsNullOrWhiteSpace(error) ? output : $"{output}\n{error}";
    }
}

public sealed class AndroidFactAttribute : FactAttribute
{
    public AndroidFactAttribute()
    {
        var serial = Environment.GetEnvironmentVariable("ONDA_ANDROID_SERIAL");
        if (string.IsNullOrWhiteSpace(serial))
        {
            Skip = "Defina ONDA_ANDROID_SERIAL com o serial de um device/emulador adb autorizado.";
        }
        else if (!File.Exists(ResolveAdb()))
        {
            Skip = "adb não encontrado; defina ONDA_ADB_EXE.";
        }
    }

    public static string ResolveAdb() =>
        Environment.GetEnvironmentVariable("ONDA_ADB_EXE")
        ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Android", "Sdk", "platform-tools", "adb.exe");
}
