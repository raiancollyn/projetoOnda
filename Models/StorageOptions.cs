namespace Onda.Models;

/// <summary>
/// Durable storage for room metadata and chat. The database belongs to the
/// app instance; empty rooms are removed from both memory and disk.
/// </summary>
public sealed class StorageOptions
{
    public string DatabasePath { get; set; } = Path.Combine("Data", "onda.db");

    /// <summary>
    /// Intervalo entre cópias automáticas do SQLite. Zero desliga o backup.
    /// </summary>
    public int BackupIntervalHours { get; set; } = 24;

    /// <summary>Quantas cópias recentes são mantidas no diretório.</summary>
    public int BackupRetention { get; set; } = 7;

    /// <summary>
    /// Pasta dos backups. Vazio usa <c>backups</c> ao lado do banco.
    /// </summary>
    public string BackupDirectory { get; set; } = string.Empty;
}
