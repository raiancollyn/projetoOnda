using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace Onda.E2E;

/// <summary>
/// Sobe o app real numa porta livre e banco temporário. As fixtures concretas
/// escolhem o provider de mídia e o ambiente extra (por exemplo, LiveKit).
/// </summary>
public abstract class OndaAppFixtureBase : IAsyncLifetime
{
    private readonly string _provider;
    private readonly IReadOnlyDictionary<string, string> _extraEnvironment;
    private readonly StringBuilder _logs = new();
    private Process? _process;
    private string? _tempDirectory;

    protected OndaAppFixtureBase(
        string provider,
        IReadOnlyDictionary<string, string>? extraEnvironment = null)
    {
        _provider = provider;
        _extraEnvironment = extraEnvironment ?? new Dictionary<string, string>();
    }

    public string BaseUrl { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        var repositoryRoot = FindRepositoryRoot();
        var appDll = Path.Combine(repositoryRoot, "bin", "Debug", "net10.0", "Onda.dll");
        if (!File.Exists(appDll))
        {
            throw new FileNotFoundException(
                "A DLL do app não foi encontrada. Compile o projeto Onda antes do E2E.",
                appDll);
        }

        var port = GetFreePort();
        BaseUrl = $"http://127.0.0.1:{port}";
        _tempDirectory = Path.Combine(
            Path.GetTempPath(),
            "onda-e2e",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDirectory);
        var databasePath = Path.Combine(_tempDirectory, "onda.db");

        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = repositoryRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add(appDll);
        startInfo.ArgumentList.Add("--urls");
        startInfo.ArgumentList.Add(BaseUrl);
        startInfo.ArgumentList.Add("--contentRoot");
        startInfo.ArgumentList.Add(repositoryRoot);

        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        startInfo.Environment["ASPNETCORE_URLS"] = BaseUrl;
        startInfo.Environment["Storage__DatabasePath"] = databasePath;
        startInfo.Environment["Storage__BackupIntervalHours"] = "0";
        startInfo.Environment["Media__Provider"] = _provider;
        startInfo.Environment["HttpsRedirection__Enabled"] = "false";
        startInfo.Environment["App__PublicUrl"] = BaseUrl;
        foreach (var (key, value) in _extraEnvironment)
        {
            startInfo.Environment[key] = value;
        }

        _process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Não foi possível iniciar o app para o E2E.");
        _process.OutputDataReceived += (_, args) => Append(args.Data);
        _process.ErrorDataReceived += (_, args) => Append(args.Data);
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();

        using var client = new HttpClient { BaseAddress = new Uri(BaseUrl) };
        for (var attempt = 0; attempt < 60; attempt++)
        {
            if (_process.HasExited)
            {
                throw new InvalidOperationException(
                    $"O app encerrou durante a inicialização.\n{_logs}");
            }

            try
            {
                using var response = await client.GetAsync("/health");
                if (response.IsSuccessStatusCode)
                {
                    return;
                }
            }
            catch (HttpRequestException)
            {
                // O servidor ainda está subindo.
            }

            await Task.Delay(500);
        }

        throw new TimeoutException($"O app não respondeu em {BaseUrl}.\n{_logs}");
    }

    public Task DisposeAsync()
    {
        if (_process is { HasExited: false })
        {
            _process.Kill(entireProcessTree: true);
            _process.WaitForExit(5000);
        }

        _process?.Dispose();
        _process = null;

        if (_tempDirectory is not null && Directory.Exists(_tempDirectory))
        {
            try
            {
                Directory.Delete(_tempDirectory, recursive: true);
            }
            catch (IOException)
            {
                // O diretório temporário é descartável.
            }
        }

        return Task.CompletedTask;
    }

    private void Append(string? line)
    {
        if (!string.IsNullOrWhiteSpace(line))
        {
            _logs.AppendLine(line);
        }
    }

    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Onda.csproj")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Raiz do projeto Onda não encontrada.");
    }
}

/// <summary>Fixture padrão: provider mesh em memória.</summary>
public sealed class OndaAppFixture() : OndaAppFixtureBase("Mesh");
