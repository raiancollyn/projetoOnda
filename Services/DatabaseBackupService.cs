using Onda.Models;

namespace Onda.Services;

/// <summary>
/// Copia o SQLite periodicamente com <c>VACUUM INTO</c> e mantém apenas as
/// cópias mais recentes. O backup não bloqueia o app e sobrevive a corrupção
/// ou remoção acidental do arquivo original.
/// </summary>
public sealed class DatabaseBackupService : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(2);

    private readonly ChatStore _store;
    private readonly StorageOptions _options;
    private readonly IHostEnvironment _environment;
    private readonly ILogger<DatabaseBackupService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DatabaseBackupService(
        ChatStore store,
        StorageOptions options,
        IHostEnvironment environment,
        ILogger<DatabaseBackupService> logger)
    {
        _store = store;
        _options = options;
        _environment = environment;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_options.BackupIntervalHours <= 0)
        {
            _logger.LogInformation("SQLite automatic backups are disabled.");
            return;
        }

        var directory = ResolveDirectory();
        _logger.LogInformation(
            "SQLite backups scheduled every {Hours}h in {Directory}, keeping {Retention} copies.",
            _options.BackupIntervalHours,
            directory,
            Math.Max(1, _options.BackupRetention));

        // Deixa o app terminar de subir e evita uma cópia nova a cada restart
        // em sequência (o backup anterior continua válido).
        try
        {
            await Task.Delay(StartupDelay, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            await BackupAsync(directory);

            try
            {
                await Task.Delay(TimeSpan.FromHours(_options.BackupIntervalHours), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task BackupAsync(string directory)
    {
        await _gate.WaitAsync();
        try
        {
            var path = await Task.Run(() =>
                _store.CreateBackup(directory, Math.Max(1, _options.BackupRetention)));

            _logger.LogInformation("SQLite backup written to {Path}.", path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            _logger.LogWarning(ex, "Could not create the SQLite backup in {Directory}.", directory);
        }
        finally
        {
            _gate.Release();
        }
    }

    private string ResolveDirectory()
    {
        if (!string.IsNullOrWhiteSpace(_options.BackupDirectory))
        {
            var configured = _options.BackupDirectory.Trim();
            return Path.IsPathRooted(configured)
                ? Path.GetFullPath(configured)
                : Path.GetFullPath(Path.Combine(_environment.ContentRootPath, configured));
        }

        var databaseDirectory = Path.GetDirectoryName(_store.DatabasePath);
        return Path.Combine(
            string.IsNullOrWhiteSpace(databaseDirectory) ? "." : databaseDirectory,
            "backups");
    }
}
