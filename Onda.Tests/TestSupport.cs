using Microsoft.Data.Sqlite;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Onda.Models;
using Onda.Services;

namespace Onda.Tests;

/// <summary>Relógio controlável para testar expiração de presença.</summary>
internal sealed class FakeTimeProvider(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan amount) => _now = _now.Add(amount);
}

internal sealed class TestHostEnvironment(string contentRoot) : IHostEnvironment
{
    public string EnvironmentName { get; set; } = "Development";
    public string ApplicationName { get; set; } = "Onda.Tests";
    public string ContentRootPath { get; set; } = contentRoot;
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}

/// <summary>
/// Banco SQLite temporário por teste. Permite simular um restart criando um
/// novo RoomService sobre o mesmo arquivo.
/// </summary>
internal sealed class OndaTestContext : IDisposable
{
    private readonly string _directory;
    private readonly Action<StorageOptions>? _configureStorage;

    public OndaTestContext(int maxParticipants = 8, Action<StorageOptions>? configureStorage = null)
    {
        _directory = Path.Combine(Path.GetTempPath(), "onda-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);

        Clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        Media = new MediaOptions { MaxParticipants = maxParticipants };
        DatabasePath = Path.Combine(_directory, "onda.db");
        _configureStorage = configureStorage;
        (Rooms, Store) = CreateService();
    }

    public FakeTimeProvider Clock { get; }
    public MediaOptions Media { get; }
    public string DatabasePath { get; }
    public string DirectoryPath => _directory;
    public RoomService Rooms { get; private set; }
    public ChatStore Store { get; private set; }

    /// <summary>Novo par RoomService/ChatStore sobre o mesmo banco (simula restart).</summary>
    public (RoomService Rooms, ChatStore Store) CreateService()
    {
        var storage = new StorageOptions { DatabasePath = DatabasePath };
        _configureStorage?.Invoke(storage);
        var store = new ChatStore(
            storage,
            new TestHostEnvironment(_directory),
            NullLogger<ChatStore>.Instance);

        var rooms = new RoomService(
            Clock,
            NullLogger<RoomService>.Instance,
            Media,
            store,
            storage);

        return (rooms, store);
    }

    /// <summary>Recria o serviço em memória mantendo o banco, como após um restart.</summary>
    public void Restart()
    {
        (Rooms, Store) = CreateService();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch
        {
            // O arquivo pode continuar aberto em algum handle; o diretório temporário é descartável.
        }
    }
}
