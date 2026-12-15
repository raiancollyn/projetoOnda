using System.Text.RegularExpressions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Onda.Models;

namespace Onda.Services;

/// <summary>
/// Arquivos do chat. O conteúdo fica no disco, fora do SQLite, em uma pasta por
/// sala; os metadados ficam em <c>room_attachments</c>. A pasta é apagada junto
/// com a sala, então o arquivo tem exatamente o mesmo tempo de vida dela.
/// </summary>
public sealed partial class AttachmentStore
{
    private const string TempPrefix = ".upload-";
    private const string TempSuffix = ".part";

    private static readonly HashSet<string> InlineImageTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png",
        "image/jpeg",
        "image/gif",
        "image/webp",
        "image/avif",
        "image/bmp"
    };

    private static readonly HashSet<string> PreviewAudioTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "audio/mpeg",
        "audio/mp4",
        "audio/aac",
        "audio/ogg",
        "audio/wav",
        "audio/webm",
        "audio/flac",
        "audio/opus"
    };

    private static readonly HashSet<string> PreviewVideoTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "video/mp4",
        "video/webm",
        "video/ogg",
        "video/quicktime"
    };

    private static readonly HashSet<string> PreviewTextTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "text/plain",
        "text/csv",
        "text/markdown",
        "text/xml",
        "application/json"
    };

    private static readonly HashSet<string> PreviewPdfTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/pdf"
    };

    // Usado apenas quando o navegador não informa um tipo útil (application/octet-stream).
    private static readonly Dictionary<string, string> ExtensionContentTypes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [".png"] = "image/png",
            [".jpg"] = "image/jpeg",
            [".jpeg"] = "image/jpeg",
            [".gif"] = "image/gif",
            [".webp"] = "image/webp",
            [".avif"] = "image/avif",
            [".bmp"] = "image/bmp",
            [".mp3"] = "audio/mpeg",
            [".wav"] = "audio/wav",
            [".ogg"] = "audio/ogg",
            [".m4a"] = "audio/mp4",
            [".aac"] = "audio/aac",
            [".flac"] = "audio/flac",
            [".opus"] = "audio/opus",
            [".mp4"] = "video/mp4",
            [".m4v"] = "video/mp4",
            [".webm"] = "video/webm",
            [".ogv"] = "video/ogg",
            [".mov"] = "video/quicktime",
            [".pdf"] = "application/pdf",
            [".txt"] = "text/plain",
            [".log"] = "text/plain",
            [".csv"] = "text/csv",
            [".md"] = "text/markdown",
            [".json"] = "application/json",
            [".xml"] = "text/xml"
        };

    private readonly SqliteDatabase _database;
    private readonly AttachmentOptions _options;
    private readonly string _root;
    private readonly ILogger<AttachmentStore> _logger;

    public AttachmentStore(
        SqliteDatabase database,
        StorageOptions options,
        IHostEnvironment environment,
        ILogger<AttachmentStore> logger)
    {
        _database = database;
        _options = options.Attachments;
        _logger = logger;

        var configured = string.IsNullOrWhiteSpace(_options.Directory)
            ? Path.Combine(Path.GetDirectoryName(database.DatabasePath) ?? ".", "attachments")
            : _options.Directory.Trim();

        _root = Path.IsPathRooted(configured)
            ? configured
            : Path.Combine(environment.ContentRootPath, configured);

        Directory.CreateDirectory(_root);
    }

    public long MaxFileBytes => _options.MaxFileBytes > 0
        ? _options.MaxFileBytes
        : 1024L * 1024 * 1024;

    public long MaxRoomBytes => _options.MaxRoomBytes > 0
        ? _options.MaxRoomBytes
        : 5L * 1024 * 1024 * 1024;

    public long MaxTotalBytes => _options.MaxTotalBytes > 0
        ? _options.MaxTotalBytes
        : 50L * 1024 * 1024 * 1024;

    public int MaxFilesPerRoom => _options.MaxFilesPerRoom > 0 ? _options.MaxFilesPerRoom : 50;

    public static string SanitizeFileName(string? raw)
    {
        var name = Path.GetFileName(raw ?? string.Empty).Trim();
        var cleaned = ControlChars().Replace(name, string.Empty);
        if (string.IsNullOrWhiteSpace(cleaned) || cleaned is "." or "..")
        {
            cleaned = "arquivo";
        }

        return cleaned.Length <= 160 ? cleaned : cleaned[..160];
    }

    public static string NormalizeContentType(string? raw, string? fileName = null)
    {
        var value = (raw ?? string.Empty).Trim().ToLowerInvariant();
        var normalized = ContentTypePattern().IsMatch(value) && value.Length <= 120
            ? value
            : "application/octet-stream";

        if (normalized == "application/octet-stream" &&
            !string.IsNullOrWhiteSpace(fileName))
        {
            var extension = Path.GetExtension(fileName);
            if (!string.IsNullOrEmpty(extension) &&
                ExtensionContentTypes.TryGetValue(extension, out var inferred))
            {
                return inferred;
            }
        }

        return normalized;
    }

    /// <summary>Imagens seguras para exibir inline na própria mensagem do chat.</summary>
    public static bool CanRenderInline(string contentType) =>
        InlineImageTypes.Contains(contentType);

    /// <summary>
    /// Tipos que o visualizador pode pedir inline com segurança (imagem, áudio,
    /// vídeo, PDF e texto). HTML/SVG e tipos ativos ficam de fora de propósito.
    /// </summary>
    public static bool CanPreviewInline(string contentType) =>
        CanRenderInline(contentType) ||
        PreviewAudioTypes.Contains(contentType) ||
        PreviewVideoTypes.Contains(contentType) ||
        PreviewTextTypes.Contains(contentType) ||
        PreviewPdfTypes.Contains(contentType);

    /// <summary>Tipo servido na prévia inline (texto sempre como text/plain).</summary>
    public static string GetPreviewContentType(string contentType) =>
        PreviewTextTypes.Contains(contentType)
            ? "text/plain; charset=utf-8"
            : contentType;

    /// <summary>
    /// Grava o corpo em um arquivo temporário e só o publica quando o tamanho
    /// declarado foi recebido por inteiro. Nunca mantém o arquivo em memória.
    /// </summary>
    public async Task<PendingAttachment> WriteAsync(
        string roomId,
        string fileName,
        string contentType,
        long declaredLength,
        Stream body,
        CancellationToken cancellationToken)
    {
        if (declaredLength <= 0)
        {
            throw new AttachmentException("O arquivo está vazio.");
        }

        if (declaredLength > MaxFileBytes)
        {
            throw new AttachmentException(
                $"O arquivo passa do limite de {FormatBytes(MaxFileBytes)}.");
        }

        var directory = GetRoomDirectory(roomId);
        Directory.CreateDirectory(directory);

        var id = Guid.NewGuid().ToString("N");
        var tempPath = Path.Combine(directory, $"{TempPrefix}{id}{TempSuffix}");
        var finalPath = Path.Combine(directory, $"{id}.bin");

        var buffer = new byte[81920];
        long total = 0;
        try
        {
            await using (var file = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                int read;
                while ((read = await body.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    total += read;
                    if (total > MaxFileBytes)
                    {
                        throw new AttachmentException(
                            $"O arquivo passa do limite de {FormatBytes(MaxFileBytes)}.");
                    }

                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }
            }

            if (total != declaredLength)
            {
                throw new AttachmentException("O envio foi interrompido antes do fim do arquivo.");
            }

            File.Move(tempPath, finalPath);
        }
        catch
        {
            TryDelete(tempPath);
            TryDelete(finalPath);
            throw;
        }

        var safeFileName = SanitizeFileName(fileName);
        return new PendingAttachment(
            id,
            roomId,
            finalPath,
            safeFileName,
            NormalizeContentType(contentType, safeFileName),
            total);
    }

    public StoredAttachment? Get(string roomId, string attachmentId)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, room_id, message_id, file_name, content_type, size_bytes, created_at_ms
            FROM room_attachments
            WHERE room_id = $roomId AND id = $id
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$roomId", roomId);
        command.Parameters.AddWithValue("$id", attachmentId);

        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new StoredAttachment(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetInt64(5),
            DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6)));
    }

    public string GetFilePath(string roomId, string attachmentId) =>
        Path.Combine(GetRoomDirectory(roomId), $"{attachmentId}.bin");

    public (long Bytes, int Count) GetRoomUsage(string roomId)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COALESCE(SUM(size_bytes), 0), COUNT(*)
            FROM room_attachments
            WHERE room_id = $roomId;
            """;
        command.Parameters.AddWithValue("$roomId", roomId);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? (reader.GetInt64(0), reader.GetInt32(1))
            : (0, 0);
    }

    public long GetTotalUsage()
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COALESCE(SUM(size_bytes), 0) FROM room_attachments;";
        return Convert.ToInt64(command.ExecuteScalar() ?? 0L);
    }

    /// <summary>Apaga um arquivo que não chegou a virar mensagem.</summary>
    public void Discard(PendingAttachment pending)
    {
        TryDelete(pending.FilePath);
    }

    public bool Delete(string roomId, string attachmentId)
    {
        using var connection = _database.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM room_attachments
            WHERE room_id = $roomId AND id = $id;
            """;
        command.Parameters.AddWithValue("$roomId", roomId);
        command.Parameters.AddWithValue("$id", attachmentId);
        var removed = command.ExecuteNonQuery() > 0;
        TryDelete(GetFilePath(roomId, attachmentId));
        return removed;
    }

    /// <summary>
    /// Remove a pasta inteira da sala. Chamado quando a sala expira, junto com
    /// a exclusão de salas, visitas e mensagens.
    /// </summary>
    public void DeleteRoomFiles(string roomId)
    {
        var directory = GetRoomDirectory(roomId);
        if (!Directory.Exists(directory))
        {
            return;
        }

        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Um arquivo ainda aberto impede a remoção; o próximo boot tenta de novo.
            _logger.LogWarning(ex, "Could not delete attachment folder for room {RoomId}.", roomId);
        }
    }

    /// <summary>Limpa uploads interrompidos e pastas de salas que não existem mais.</summary>
    public void PruneOrphans(DateTimeOffset olderThan)
    {
        try
        {
            foreach (var directory in Directory.EnumerateDirectories(_root))
            {
                var roomId = Path.GetFileName(directory);
                if (!RoomExists(roomId))
                {
                    TryDeleteDirectory(directory);
                    continue;
                }

                foreach (var temp in Directory.EnumerateFiles(directory, $"{TempPrefix}*{TempSuffix}"))
                {
                    if (File.GetLastWriteTimeUtc(temp) < olderThan.UtcDateTime)
                    {
                        TryDelete(temp);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not prune attachment storage at {Root}.", _root);
        }
    }

    private bool RoomExists(string roomId)
    {
        try
        {
            using var connection = _database.OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1 FROM rooms WHERE id = $id LIMIT 1;";
            command.Parameters.AddWithValue("$id", roomId);
            return command.ExecuteScalar() is not null;
        }
        catch
        {
            // Na dúvida, não apaga: a pasta é mais barata que perder um arquivo.
            return true;
        }
    }

    private string GetRoomDirectory(string roomId)
    {
        var safe = RoomCodePattern().IsMatch(roomId) ? roomId : "invalid";
        var path = Path.Combine(_root, safe);
        var full = Path.GetFullPath(path);
        var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_root))
            + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Caminho de anexo fora da pasta permitida.");
        }

        return full;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void TryDeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not delete orphan attachment folder {Path}.", path);
        }
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / (1024d * 1024 * 1024):0.#} GB",
        >= 1024L * 1024 => $"{bytes / (1024d * 1024):0.#} MB",
        >= 1024 => $"{bytes / 1024d:0.#} KB",
        _ => $"{bytes} B"
    };

    [GeneratedRegex(@"^[a-z0-9]{4,12}$", RegexOptions.CultureInvariant)]
    private static partial Regex RoomCodePattern();

    [GeneratedRegex(@"[\u0000-\u001f\u007f]", RegexOptions.CultureInvariant)]
    private static partial Regex ControlChars();

    [GeneratedRegex(@"^[a-z0-9][a-z0-9.+-]*/[a-z0-9][a-z0-9.+-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex ContentTypePattern();
}

public sealed record PendingAttachment(
    string Id,
    string RoomId,
    string FilePath,
    string FileName,
    string ContentType,
    long SizeBytes)
{
    public bool IsImage => AttachmentStore.CanRenderInline(ContentType);
}

public sealed class AttachmentException(string message) : Exception(message);
