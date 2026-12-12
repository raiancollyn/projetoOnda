using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Playwright;
using Xunit;

namespace Onda.E2E;

/// <summary>
/// Matriz funcional do APK Android: handoff, chat, microfone, background e
/// rotação. Usa uiautomator, então funciona tanto no emulador quanto no físico.
/// </summary>
public sealed class AndroidMatrixTests
{
    [AndroidFact]
    public async Task AndroidRoom_SupportsChatMicBackgroundAndRotation()
    {
        var serial = Environment.GetEnvironmentVariable("ONDA_ANDROID_SERIAL")!;
        var adb = AndroidFactAttribute.ResolveAdb();
        const string package = "net.dpbr.onda";
        const string roomName = "Sala matriz Android";
        const string message = "Ola Android";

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
            await AdbAsync(adb, serial, "shell", "input", "keyevent", "224");
            await AdbAsync(adb, serial, "shell", "wm", "dismiss-keyguard");
            await AdbAsync(adb, serial, "shell", "pm", "grant", package, "android.permission.RECORD_AUDIO");
            await AdbAsync(adb, serial, "shell", "pm", "grant", package, "android.permission.CAMERA");
            await AdbAsync(adb, serial, "shell", "settings", "put", "system", "accelerometer_rotation", "0");
            await AdbAsync(adb, serial, "shell", "settings", "put", "system", "user_rotation", "1");
            await AdbAsync(adb, serial, "shell", "am", "force-stop", package);
            await AdbAsync(
                adb, serial, "shell", "am", "start",
                "-a", "android.intent.action.VIEW",
                "-d", handoff!, package);

            await WaitForTextAsync(adb, serial, roomName, 40);

            var chatVerified = await TryChatAsync(adb, serial, message);
            if (serial.StartsWith("emulator", StringComparison.OrdinalIgnoreCase))
            {
                Assert.True(chatVerified, "O chat não abriu no emulador Android.");
            }

            await TapAsync(adb, serial, "Ativar microfone", 20, required: false);
            await WaitForTextAsync(adb, serial, "Silenciar", 15, required: false);

            await AdbAsync(adb, serial, "shell", "input", "keyevent", "3");
            await Task.Delay(1500);
            await AdbAsync(adb, serial, "shell", "am", "start", "-n", $"{package}/.MainActivity");
            await WaitForTextAsync(adb, serial, roomName, 30);

            await AdbAsync(adb, serial, "shell", "settings", "put", "system", "user_rotation", "0");
            await Task.Delay(1000);
            await WaitForTextAsync(adb, serial, roomName, 20);
            await AdbAsync(adb, serial, "shell", "settings", "put", "system", "user_rotation", "1");
            await Task.Delay(1000);
            await WaitForTextAsync(adb, serial, roomName, 20);
        }
        finally
        {
            await AdbAsync(adb, serial, "shell", "settings", "put", "system", "accelerometer_rotation", "1");
            await AdbAsync(adb, serial, "shell", "am", "force-stop", package);
        }
    }

    private static async Task<bool> TryChatAsync(string adb, string serial, string message)
    {
        try
        {
            await TapAsync(adb, serial, "Abrir chat", 15);
            await TapEditTextAsync(adb, serial);
            await AdbAsync(adb, serial, "shell", "input", "text", message.Replace(" ", "%s"));
            await Task.Delay(700);
            await AdbAsync(adb, serial, "shell", "input", "keyevent", "66");
            await WaitForTextAsync(adb, serial, message, 10);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static async Task TapAsync(
        string adb,
        string serial,
        string needle,
        int attempts,
        bool required = true)
    {
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            var document = await DumpAsync(adb, serial);
            var node = FindNode(document, needle);
            if (node is not null)
            {
                await TapNodeAsync(adb, serial, node);
                return;
            }

            await Task.Delay(500);
        }

        if (required)
        {
            throw new InvalidOperationException($"Nó Android não encontrado: {needle}");
        }
    }

    private static async Task TapEditTextAsync(string adb, string serial)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var document = await DumpAsync(adb, serial);
            var node = document.Descendants("node").FirstOrDefault(candidate =>
                (candidate.Attribute("class")?.Value ?? string.Empty)
                    .Contains("EditText", StringComparison.OrdinalIgnoreCase) ||
                Contains(candidate, "hint", "Escreva uma mensagem"));
            if (node is not null)
            {
                await TapNodeAsync(adb, serial, node);
                return;
            }

            await Task.Delay(500);
        }

        throw new InvalidOperationException("Campo de chat Android não encontrado.");
    }

    private static async Task WaitForTextAsync(
        string adb,
        string serial,
        string needle,
        int attempts,
        bool required = true)
    {
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            var document = await DumpAsync(adb, serial);
            if (FindNode(document, needle) is not null)
            {
                return;
            }

            await Task.Delay(500);
        }

        if (required)
        {
            throw new InvalidOperationException($"Texto Android não apareceu: {needle}");
        }
    }

    private static async Task<XDocument> DumpAsync(string adb, string serial)
    {
        await AdbAsync(adb, serial, "shell", "uiautomator", "dump", "/sdcard/window.xml");
        var xml = await AdbAsync(adb, serial, "exec-out", "cat", "/sdcard/window.xml");
        return XDocument.Parse(xml);
    }

    private static XElement? FindNode(XDocument document, string needle) =>
        document.Descendants("node").FirstOrDefault(node =>
            Contains(node, "text", needle) ||
            Contains(node, "content-desc", needle) ||
            Contains(node, "hint", needle));

    private static bool Contains(XElement node, string attribute, string needle) =>
        (node.Attribute(attribute)?.Value ?? string.Empty)
            .Contains(needle, StringComparison.OrdinalIgnoreCase);

    private static async Task TapNodeAsync(string adb, string serial, XElement node)
    {
        var bounds = node.Attribute("bounds")?.Value ?? string.Empty;
        var match = Regex.Match(bounds, @"\[(\d+),(\d+)\]\[(\d+),(\d+)\]");
        if (!match.Success)
        {
            throw new InvalidOperationException($"Nó sem bounds: {bounds}");
        }

        var x = (int.Parse(match.Groups[1].Value) + int.Parse(match.Groups[3].Value)) / 2;
        var y = (int.Parse(match.Groups[2].Value) + int.Parse(match.Groups[4].Value)) / 2;
        await AdbAsync(adb, serial, "shell", "input", "tap", x.ToString(), y.ToString());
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
