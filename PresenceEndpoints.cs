using System.Text;
using System.Text.Json;
using Onda.Services;

namespace Onda;

public static class PresenceEndpoints
{
    /// <summary>
    /// Presence secret issued at join time. Native clients cannot send the
    /// identity cookie, so they authenticate with this header instead.
    /// </summary>
    public const string TokenHeader = "X-Onda-Presence-Token";

    public sealed record PresencePing(string RoomId, string GuestId, string? Token = null);

    public sealed record NativeMediaPing(
        string RoomId,
        string GuestId,
        string? Name,
        int AvatarTone,
        string? Token = null);

    public sealed record MediaStatePing(
        string RoomId,
        string GuestId,
        bool MicOn,
        bool CameraOn,
        bool ScreenOn,
        bool ScreenWithAudio,
        string? Token = null);

    public sealed record SpeakingPing(
        string RoomId,
        string GuestId,
        bool Speaking,
        string? Token = null);

    /// <param name="requireToken">
    /// When true, requests without a valid cookie or presence token are refused.
    /// Keep it off only while native clients older than the token rollout exist.
    /// </param>
    public static IEndpointRouteBuilder MapPresenceEndpoints(
        this IEndpointRouteBuilder endpoints,
        bool requireToken = true)
    {
        endpoints.MapPost("/api/presence/heartbeat", (
            PresencePing? ping,
            HttpContext context,
            RoomService rooms,
            GuestIdentityStore identities,
            PresenceRateLimiter limiter) =>
        {
            if (ping is null ||
                string.IsNullOrWhiteSpace(ping.RoomId) ||
                string.IsNullOrWhiteSpace(ping.GuestId))
            {
                return Results.BadRequest();
            }

            if (!IsAuthorized(context, rooms, identities, ping.RoomId, ping.GuestId, ping.Token, requireToken))
            {
                return Unauthorized();
            }

            if (LimitParticipant(limiter, ping.RoomId, ping.GuestId) is { } limited)
            {
                return limited;
            }

            rooms.TouchFromClient(ping.RoomId, ping.GuestId);
            return Results.NoContent();
        }).RequireRateLimiting("presence");

        endpoints.MapPost("/api/presence/native", (
            NativeMediaPing? ping,
            HttpContext context,
            RoomService rooms,
            GuestIdentityStore identities,
            PresenceRateLimiter limiter) =>
        {
            if (ping is null ||
                string.IsNullOrWhiteSpace(ping.RoomId) ||
                string.IsNullOrWhiteSpace(ping.GuestId))
            {
                return Results.BadRequest();
            }

            if (!IsAuthorized(
                context,
                rooms,
                identities,
                ping.RoomId,
                ping.GuestId,
                ping.Token,
                requireToken,
                allowCreate: true))
            {
                return Unauthorized();
            }

            if (LimitParticipant(limiter, ping.RoomId, ping.GuestId) is { } limited)
            {
                return limited;
            }

            rooms.TouchNativeMedia(
                ping.RoomId,
                ping.GuestId,
                ping.Name,
                ping.AvatarTone,
                ResolveToken(context, ping.Token));
            return Results.NoContent();
        }).RequireRateLimiting("presence");

        endpoints.MapPost("/api/presence/media", (
            MediaStatePing? ping,
            HttpContext context,
            RoomService rooms,
            GuestIdentityStore identities,
            PresenceRateLimiter limiter) =>
        {
            if (ping is null ||
                string.IsNullOrWhiteSpace(ping.RoomId) ||
                string.IsNullOrWhiteSpace(ping.GuestId))
            {
                return Results.BadRequest();
            }

            if (!IsAuthorized(context, rooms, identities, ping.RoomId, ping.GuestId, ping.Token, requireToken))
            {
                return Unauthorized();
            }

            if (LimitParticipant(limiter, ping.RoomId, ping.GuestId) is { } limited)
            {
                return limited;
            }

            rooms.UpdateMediaState(
                ping.RoomId,
                ping.GuestId,
                ping.MicOn,
                ping.CameraOn,
                ping.ScreenOn,
                ping.ScreenWithAudio);
            return Results.NoContent();
        }).RequireRateLimiting("presence");

        endpoints.MapPost("/api/presence/speaking", (
            SpeakingPing? ping,
            HttpContext context,
            RoomService rooms,
            GuestIdentityStore identities,
            PresenceRateLimiter limiter) =>
        {
            if (ping is null ||
                string.IsNullOrWhiteSpace(ping.RoomId) ||
                string.IsNullOrWhiteSpace(ping.GuestId))
            {
                return Results.BadRequest();
            }

            if (!IsAuthorized(context, rooms, identities, ping.RoomId, ping.GuestId, ping.Token, requireToken))
            {
                return Unauthorized();
            }

            if (LimitParticipant(limiter, ping.RoomId, ping.GuestId) is { } limited)
            {
                return limited;
            }

            rooms.UpdateSpeaking(ping.RoomId, ping.GuestId, ping.Speaking);
            return Results.NoContent();
        }).RequireRateLimiting("presence");

        endpoints.MapPost("/api/presence/leave", async (
            HttpContext context,
            RoomService rooms,
            GuestIdentityStore identities) =>
        {
            var ping = await ReadPresencePingAsync(context);
            if (ping is null ||
                string.IsNullOrWhiteSpace(ping.RoomId) ||
                string.IsNullOrWhiteSpace(ping.GuestId))
            {
                return Results.BadRequest();
            }

            // Leaving removes someone from the room, so it always needs proof of
            // identity; the legacy no-token path is not accepted here.
            if (!IsAuthorized(context, rooms, identities, ping.RoomId, ping.GuestId, ping.Token, requireToken: true))
            {
                return Unauthorized();
            }

            rooms.LeaveRoom(ping.RoomId, ping.GuestId);
            return Results.NoContent();
        }).RequireRateLimiting("presence");

        return endpoints;
    }

    private static readonly JsonSerializerOptions PresenceJsonOptions =
        new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Reads the leave payload from JSON or from the <c>text/plain</c> body that
    /// <c>navigator.sendBeacon</c> produces for a Blob with a JSON type.
    /// </summary>
    private static async Task<PresencePing?> ReadPresencePingAsync(HttpContext context)
    {
        try
        {
            if (context.Request.HasJsonContentType())
            {
                return await context.Request.ReadFromJsonAsync<PresencePing>();
            }

            using var reader = new StreamReader(
                context.Request.Body,
                Encoding.UTF8,
                detectEncodingFromByteOrderMarks: false,
                leaveOpen: true);
            var body = await reader.ReadToEndAsync(context.RequestAborted);
            return string.IsNullOrWhiteSpace(body)
                ? null
                : JsonSerializer.Deserialize<PresencePing>(body, PresenceJsonOptions);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static IResult Unauthorized() =>
        // A JSON body keeps StatusCodePages from re-executing the 401 as a page.
        Results.Json(new { error = "presence_unauthorized" }, statusCode: StatusCodes.Status401Unauthorized);

    private static IResult? LimitParticipant(
        PresenceRateLimiter limiter,
        string roomId,
        string guestId) =>
        limiter.TryAcquire(roomId, guestId)
            ? null
            : Results.Json(
                new { error = "presence_rate_limited" },
                statusCode: StatusCodes.Status429TooManyRequests);

    private static string? ResolveToken(HttpContext context, string? bodyToken)
    {
        var headerToken = context.Request.Headers[TokenHeader].ToString();
        return string.IsNullOrWhiteSpace(headerToken) ? bodyToken : headerToken;
    }

    private static bool IsAuthorized(
        HttpContext context,
        RoomService rooms,
        GuestIdentityStore identities,
        string roomId,
        string guestId,
        string? bodyToken,
        bool requireToken,
        bool allowCreate = false)
    {
        var cookieToken = context.Request.Cookies[GuestIdentityStore.CookieName];
        if (!string.IsNullOrWhiteSpace(cookieToken) &&
            identities.TryResolve(cookieToken, out var identity))
        {
            // A browser may only act for the identity its own cookie represents.
            return string.Equals(identity.Id, guestId, StringComparison.Ordinal);
        }

        var token = ResolveToken(context, bodyToken);
        if (rooms.IsPresenceTokenValid(roomId, guestId, token))
        {
            return true;
        }

        // The native service keeps its token in memory across app and server
        // restarts. If the room came back without this participant, it may
        // re-create itself with the token it already has.
        if (allowCreate &&
            !string.IsNullOrWhiteSpace(token) &&
            rooms.CanCreateNativePresence(roomId, guestId))
        {
            return true;
        }

        // Transitional path for native builds released before presence tokens.
        // A request that carries a wrong token is always refused.
        return !requireToken && string.IsNullOrWhiteSpace(token);
    }
}

