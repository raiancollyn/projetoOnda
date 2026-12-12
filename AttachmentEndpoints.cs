using Onda.Models;
using Onda.Services;

namespace Onda;

public static class AttachmentEndpoints
{
    /// <summary>
    /// Upload e download dos arquivos do chat. O corpo é lido como stream puro
    /// (Content-Type application/octet-stream) para não passar pelo limite de
    /// mensagem do SignalR nem carregar o arquivo inteiro na memória.
    /// </summary>
    public static IEndpointRouteBuilder MapAttachmentEndpoints(
        this IEndpointRouteBuilder endpoints,
        long maxFileBytes)
    {
        endpoints.MapPost("/api/rooms/{code}/attachments", async (
            string code,
            HttpContext context,
            GuestSession guest,
            RoomService rooms,
            CancellationToken cancellationToken) =>
        {
            var length = context.Request.ContentLength ?? -1;
            if (length <= 0)
            {
                return Error(
                    StatusCodes.Status411LengthRequired,
                    "O envio precisa informar o tamanho do arquivo.");
            }

            if (length > maxFileBytes)
            {
                return Error(
                    StatusCodes.Status413PayloadTooLarge,
                    $"O arquivo passa do limite de {FormatBytes(maxFileBytes)}.");
            }

            string fileName;
            try
            {
                fileName = Uri.UnescapeDataString(
                    context.Request.Headers["X-Onda-File-Name"].ToString());
            }
            catch (UriFormatException)
            {
                fileName = "arquivo";
            }

            if (string.IsNullOrWhiteSpace(fileName))
            {
                return Error(StatusCodes.Status400BadRequest, "Informe o nome do arquivo.");
            }

            var result = await rooms.SaveAttachmentAsync(
                code,
                guest.Id,
                fileName,
                context.Request.ContentType,
                length,
                context.Request.Body,
                cancellationToken);

            if (result.Status == ChatSendStatus.Ignored)
            {
                return Results.NoContent();
            }

            if (!result.Success || result.Attachment is null)
            {
                return Error(StatusCodes.Status400BadRequest, result.Error ?? "Envio recusado.");
            }

            return Results.Json(
                new
                {
                    id = result.Attachment.Id,
                    fileName = result.Attachment.FileName,
                    sizeBytes = result.Attachment.SizeBytes,
                    contentType = result.Attachment.ContentType,
                    isImage = result.Attachment.IsImage
                },
                statusCode: StatusCodes.Status201Created);
        })
            .RequireRateLimiting("upload")
            .AllowAnonymous();

        endpoints.MapGet("/api/rooms/{code}/attachments/{attachmentId}", (
            string code,
            string attachmentId,
            GuestSession guest,
            RoomService rooms) =>
        {
            var file = rooms.GetAttachmentDownload(code, guest.Id, attachmentId);
            if (file is null)
            {
                return Error(StatusCodes.Status404NotFound, "Arquivo não encontrado.");
            }

            var inline = AttachmentStore.CanRenderInline(file.ContentType);
            return inline
                ? Results.File(
                    file.FilePath,
                    file.ContentType,
                    enableRangeProcessing: true)
                : Results.File(
                    file.FilePath,
                    file.ContentType,
                    fileDownloadName: file.FileName,
                    enableRangeProcessing: true);
        }).AllowAnonymous();

        return endpoints;
    }

    private static IResult Error(int status, string message) =>
        Results.Json(new { error = message }, statusCode: status);

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / (1024d * 1024 * 1024):0.#} GB",
        >= 1024L * 1024 => $"{bytes / (1024d * 1024):0.#} MB",
        >= 1024 => $"{bytes / 1024d:0.#} KB",
        _ => $"{bytes} B"
    };
}
