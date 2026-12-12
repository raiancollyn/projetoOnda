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

    /// <summary>Arquivos enviados no chat, presos ao tempo de vida da sala.</summary>
    public AttachmentOptions Attachments { get; set; } = new();

    /// <summary>
    /// Dias que uma identidade de convidado fica guardada no SQLite. Zero
    /// desliga o expurgo. O expurgo roda junto com o janitor das salas.
    /// </summary>
    public int GuestIdentityTtlDays { get; set; } = 90;
}

public sealed class AttachmentOptions
{
    /// <summary>Vazio usa <c>attachments</c> ao lado do banco.</summary>
    public string Directory { get; set; } = string.Empty;

    public long MaxFileBytes { get; set; } = 1024L * 1024 * 1024;

    public long MaxRoomBytes { get; set; } = 5L * 1024 * 1024 * 1024;

    public long MaxTotalBytes { get; set; } = 50L * 1024 * 1024 * 1024;

    public int MaxFilesPerRoom { get; set; } = 50;
}
