using Onda;
using Onda.Components;
using Onda.Models;
using Onda.Services;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using System.Text.Json;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);
const string CspNonceItemKey = "onda.csp-nonce";
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.AddDebug();

var mediaOptions = builder.Configuration.GetSection("Media").Get<MediaOptions>() ?? new MediaOptions();
mediaOptions.Normalize();
var storageOptions = builder.Configuration.GetSection("Storage").Get<StorageOptions>() ?? new StorageOptions();

builder.Services.AddSingleton(mediaOptions);
builder.Services.AddSingleton(storageOptions);
builder.Services.AddSingleton<ChatStore>();
builder.Services.AddSingleton<LiveKitTokenService>();
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<RoomService>();
builder.Services.AddSingleton<GuestIdentityStore>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<GuestSession>();
builder.Services.AddScoped<PresenceWatchdog>();
builder.Services.AddScoped<CircuitHandler, PresenceCircuitHandler>();
builder.Services.AddScoped<ToastService>();
builder.Services.AddHostedService<RoomJanitor>();
builder.Services.AddMemoryCache();
if (builder.Configuration.GetValue("Security:TrustForwardedHeaders", false))
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        // Only for deployments behind a reverse proxy you control: this trusts
        // X-Forwarded-* from any peer, which is how the rate limiter sees the
        // real client address instead of the proxy's.
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
    });
}
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    // Heartbeats, media/speaking updates and native pings are frequent but small.
    // The limit is per IP and intentionally generous for shared NAT networks.
    options.AddPolicy("presence", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 600,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    // Room-existence checks and download redirects are cheap but should not be
    // used to enumerate rooms or hammer the GitHub API.
    options.AddPolicy("api", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});
builder.Services.AddHttpClient("github", client =>
{
    client.Timeout = TimeSpan.FromSeconds(10);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("OndaWeb/1.0");
});

var app = builder.Build();

app.Logger.LogInformation(
    "Media provider: {Provider}. Room capacity: {Capacity}. LiveKit URL: {LiveKitUrl}.",
    mediaOptions.EffectiveProvider,
    mediaOptions.EffectiveMaxParticipants,
    mediaOptions.IsLiveKitConfigured ? mediaOptions.LiveKit.Url : "(not configured)");

string? liveKitConnectSource = null;
if (Uri.TryCreate(mediaOptions.LiveKit.Url, UriKind.Absolute, out var liveKitUri))
{
    // O cliente LiveKit usa o WebSocket e também faz uma validação HTTP no
    // mesmo host; os dois esquemas precisam estar no connect-src.
    var liveKitAuthority = liveKitUri.Authority;
    var liveKitHttpScheme = liveKitUri.Scheme is "wss" or "https" ? "https" : "http";
    liveKitConnectSource =
        $"{liveKitUri.Scheme}://{liveKitAuthority} {liveKitHttpScheme}://{liveKitAuthority}";
}
var enforceContentSecurityPolicy = app.Configuration.GetValue("Security:CspEnforce", false);
var requirePresenceToken = app.Configuration.GetValue("Security:RequirePresenceToken", false);
if (!requirePresenceToken)
{
    app.Logger.LogWarning(
        "Security:RequirePresenceToken is off: presence requests without a cookie or token are still accepted for legacy native clients. Turn it on after the app update reaches users.");
}

if (app.Configuration.GetValue("Security:TrustForwardedHeaders", false))
{
    app.UseForwardedHeaders();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
if (!app.Environment.IsDevelopment() &&
    app.Configuration.GetValue("HttpsRedirection:Enabled", true))
{
    app.UseHttpsRedirection();
}

app.Use(async (context, next) =>
{
    var store = context.RequestServices.GetRequiredService<GuestIdentityStore>();
    var token = context.Request.Cookies[GuestIdentityStore.CookieName];
    if (string.IsNullOrWhiteSpace(token))
    {
        store.CreateForNewToken(out token);
        context.Response.Cookies.Append(
            GuestIdentityStore.CookieName,
            token,
            new CookieOptions
            {
                HttpOnly = true,
                // Behind a TLS proxy the request is HTTPS once forwarded headers
                // are honored. Plain-HTTP LAN deployments keep working.
                Secure = context.Request.IsHttps,
                SameSite = SameSiteMode.Lax,
                Path = "/",
                Expires = DateTimeOffset.UtcNow.AddYears(1)
            });
    }

    context.Items[GuestIdentityStore.CookieName] = token;
    await next();
});

app.UseAntiforgery();

app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["Referrer-Policy"] = "same-origin";
    headers["Permissions-Policy"] = "camera=(self), microphone=(self), display-capture=(self), fullscreen=(self)";
    headers["X-Frame-Options"] = "DENY";
    headers["X-Permitted-Cross-Domain-Policies"] = "none";

    // API responses keep their real status code (401, 429, ...) instead of being
    // rewritten by the status-code pages into the /not-found HTML page.
    if (context.Request.Path.StartsWithSegments("/api") &&
        context.Features.Get<IStatusCodePagesFeature>() is { } statusPages)
    {
        statusPages.Enabled = false;
    }

    var publicOrigin = (app.Configuration["App:PublicUrl"] ?? string.Empty).TrimEnd('/');
    if (string.IsNullOrWhiteSpace(publicOrigin))
    {
        publicOrigin = $"{context.Request.Scheme}://{context.Request.Host}";
    }

    var socketOrigin = publicOrigin.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        ? $"wss://{publicOrigin["https://".Length..]}"
        : $"ws://{publicOrigin["http://".Length..]}";

    var connectSources = $"'self' {socketOrigin}";
    if (!string.IsNullOrWhiteSpace(liveKitConnectSource))
    {
        connectSources += $" {liveKitConnectSource}";
    }

    // Blazor renders the module import map as an inline script. A per-request
    // nonce keeps script-src strict without opening the policy to 'unsafe-inline'.
    var cspNonce = Convert.ToBase64String(
        System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
    context.Items[CspNonceItemKey] = cspNonce;

    var contentSecurityPolicy = string.Join("; ", new[]
    {
        "default-src 'self'",
        "base-uri 'self'",
        "object-src 'none'",
        "frame-ancestors 'none'",
        "form-action 'self'",
        $"script-src 'self' 'nonce-{cspNonce}' 'wasm-unsafe-eval'",
        "style-src 'self' 'unsafe-inline'",
        "img-src 'self' data: blob:",
        "media-src 'self' blob:",
        "font-src 'self' data:",
        $"connect-src {connectSources}",
        "worker-src 'self' blob:",
        "manifest-src 'self'"
    });

    // Enforced subset: safe directives that do not depend on the JS bundle.
    headers["Content-Security-Policy"] =
        "frame-ancestors 'none'; base-uri 'self'; object-src 'none'; form-action 'self'";

    // The full policy starts in Report-Only. Set Security__CspEnforce=true after
    // checking the browser console for violations on the real deployment.
    headers[enforceContentSecurityPolicy
        ? "Content-Security-Policy"
        : "Content-Security-Policy-Report-Only"] = contentSecurityPolicy;

    await next();
});

app.UseRateLimiter();

// Social crawlers do not execute Blazor. Serve a small HTML shell with the
// room-specific Open Graph data so WhatsApp, Telegram and similar apps can
// render a useful preview for shared room links.
app.Use(async (context, next) =>
{
    if ((!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method)) ||
        !context.Request.Path.StartsWithSegments("/sala", out var remaining))
    {
        await next();
        return;
    }

    var userAgent = context.Request.Headers.UserAgent.ToString();
    if (!LooksLikeSocialCrawler(userAgent))
    {
        await next();
        return;
    }

    var code = remaining.Value?.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries)
        .FirstOrDefault();
    if (string.IsNullOrWhiteSpace(code))
    {
        await next();
        return;
    }

    var roomService = context.RequestServices.GetRequiredService<RoomService>();
    var room = roomService.GetSnapshot(code);
    if (room is null)
    {
        await next();
        return;
    }

    static bool LooksLikeSocialCrawler(string userAgent)
    {
        string[] markers =
        [
            "WhatsApp",
            "facebookexternalhit",
            "Facebot",
            "Twitterbot",
            "TelegramBot",
            "Slackbot",
            "Discordbot",
            "LinkedInBot",
            "Pinterest",
            "SkypeUriPreview",
            "Applebot",
            "Embedly",
            "Quora Link Preview",
            "redditbot"
        ];

        return markers.Any(marker => userAgent.Contains(marker, StringComparison.OrdinalIgnoreCase));
    }

    var encoder = System.Text.Encodings.Web.HtmlEncoder.Default;
    var title = $"{room.Name} no Onda";
    var description = room.Participants.Count == 0
        ? "Entre nesta sala do Onda para conversar por voz, compartilhar a tela e trocar mensagens."
        : $"{room.Participants.Count} pessoa{(room.Participants.Count == 1 ? "" : "s")} na sala. Entre pelo link para conversar por voz, compartilhar a tela e trocar mensagens.";
    var publicOrigin = (app.Configuration["App:PublicUrl"] ?? string.Empty).TrimEnd('/');
    if (string.IsNullOrWhiteSpace(publicOrigin))
    {
        publicOrigin = $"{context.Request.Scheme}://{context.Request.Host}";
    }

    var roomUrl = $"{publicOrigin}/sala/{Uri.EscapeDataString(room.Id)}";
    var imageUrl = $"{publicOrigin}/og/onda-share.png?v=1";
    var html = $"""
        <!doctype html>
        <html lang="pt-BR">
        <head>
          <meta charset="utf-8" />
          <meta name="viewport" content="width=device-width, initial-scale=1" />
          <title>{encoder.Encode(title)}</title>
          <meta name="description" content="{encoder.Encode(description)}" />
          <meta property="og:site_name" content="Onda" />
          <meta property="og:title" content="{encoder.Encode(title)}" />
          <meta property="og:description" content="{encoder.Encode(description)}" />
          <meta property="og:type" content="website" />
          <meta property="og:locale" content="pt_BR" />
          <meta property="og:url" content="{encoder.Encode(roomUrl)}" />
          <meta property="og:image" content="{encoder.Encode(imageUrl)}" />
          <meta property="og:image:secure_url" content="{encoder.Encode(imageUrl)}" />
          <meta property="og:image:type" content="image/png" />
          <meta property="og:image:width" content="1200" />
          <meta property="og:image:height" content="630" />
          <meta property="og:image:alt" content="Onda: conversas que fluem. Voz, tela e presença no navegador, no Windows e no Android." />
          <meta name="twitter:card" content="summary_large_image" />
          <meta name="twitter:title" content="{encoder.Encode(title)}" />
          <meta name="twitter:description" content="{encoder.Encode(description)}" />
          <meta name="twitter:image" content="{encoder.Encode(imageUrl)}" />
          <link rel="image_src" href="{encoder.Encode(imageUrl)}" />
          <link rel="canonical" href="{encoder.Encode(roomUrl)}" />
        </head>
        <body>
          <p><a href="{encoder.Encode(roomUrl)}">Abrir a sala {encoder.Encode(room.Name)} no Onda</a></p>
        </body>
        </html>
        """;

    context.Response.StatusCode = StatusCodes.Status200OK;
    context.Response.ContentType = "text/html; charset=utf-8";
    context.Response.Headers.CacheControl = "public,max-age=60";
    if (HttpMethods.IsHead(context.Request.Method))
    {
        return;
    }

    await context.Response.WriteAsync(html, context.RequestAborted);
});

app.MapStaticAssets();
var staticContentTypes = new FileExtensionContentTypeProvider();
staticContentTypes.Mappings[".webmanifest"] = "application/manifest+json";
app.UseStaticFiles(new StaticFileOptions
{
    ContentTypeProvider = staticContentTypes
});
app.MapPresenceEndpoints(requirePresenceToken);
app.MapGet("/health", () => Results.Ok(new
{
    status = "ok",
    mediaProvider = mediaOptions.EffectiveProvider,
    capacity = mediaOptions.EffectiveMaxParticipants,
    chatStorage = "sqlite"
})).AllowAnonymous();

app.MapGet("/api/rooms/{code}/exists", (string code, RoomService rooms) =>
{
    return Results.Ok(new { exists = rooms.RoomExists(code) });
}).AllowAnonymous().RequireRateLimiting("api");

app.MapGet("/download/android", async (
    IHttpClientFactory httpClientFactory,
    IMemoryCache memoryCache,
    CancellationToken cancellationToken) =>
{
    const string releasesPage = "https://github.com/raiancollyn/ondaMobile/releases/latest";
    const string cacheKey = "onda-android-apk-download";

    if (memoryCache.TryGetValue(cacheKey, out string? cachedUrl) &&
        !string.IsNullOrWhiteSpace(cachedUrl))
    {
        return Results.Redirect(cachedUrl);
    }

    try
    {
        var client = httpClientFactory.CreateClient("github");
        using var response = await client.GetAsync(
            "https://api.github.com/repos/raiancollyn/ondaMobile/releases/latest",
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            app.Logger.LogWarning(
                "GitHub release lookup returned {StatusCode} for the Android download.",
                response.StatusCode);
            return Results.Redirect(releasesPage);
        }

        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(cancellationToken));

        string? downloadUrl = null;
        if (document.RootElement.TryGetProperty("assets", out var assets))
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var nameElement)
                    ? nameElement.GetString()
                    : null;

                if (string.IsNullOrWhiteSpace(name) ||
                    !name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                downloadUrl = asset.TryGetProperty("browser_download_url", out var urlElement)
                    ? urlElement.GetString()
                    : null;

                if (!string.IsNullOrWhiteSpace(downloadUrl))
                {
                    break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(downloadUrl))
        {
            return Results.Redirect(releasesPage);
        }

        memoryCache.Set(cacheKey, downloadUrl, TimeSpan.FromMinutes(10));
        return Results.Redirect(downloadUrl);
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning(ex, "Could not resolve the latest Android APK.");
        return Results.Redirect(releasesPage);
    }
}).AllowAnonymous().RequireRateLimiting("api");

app.MapGet("/download/desktop", async (
    IHttpClientFactory httpClientFactory,
    IMemoryCache memoryCache,
    CancellationToken cancellationToken) =>
{
    const string releasesPage = "https://github.com/raiancollyn/ondaDesktop/releases/latest";
    const string cacheKey = "onda-desktop-installer-download";

    if (memoryCache.TryGetValue(cacheKey, out string? cachedUrl) &&
        !string.IsNullOrWhiteSpace(cachedUrl))
    {
        return Results.Redirect(cachedUrl);
    }

    try
    {
        var client = httpClientFactory.CreateClient("github");
        using var response = await client.GetAsync(
            "https://api.github.com/repos/raiancollyn/ondaDesktop/releases/latest",
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            app.Logger.LogWarning(
                "GitHub release lookup returned {StatusCode} for the desktop download.",
                response.StatusCode);
            return Results.Redirect(releasesPage);
        }

        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(cancellationToken));

        string? downloadUrl = null;
        if (document.RootElement.TryGetProperty("assets", out var assets))
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var nameElement)
                    ? nameElement.GetString()
                    : null;

                if (string.IsNullOrWhiteSpace(name) ||
                    !name.StartsWith("Onda-Setup-", StringComparison.OrdinalIgnoreCase) ||
                    !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                downloadUrl = asset.TryGetProperty("browser_download_url", out var urlElement)
                    ? urlElement.GetString()
                    : null;

                if (!string.IsNullOrWhiteSpace(downloadUrl))
                {
                    break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(downloadUrl))
        {
            return Results.Redirect(releasesPage);
        }

        memoryCache.Set(cacheKey, downloadUrl, TimeSpan.FromMinutes(10));
        return Results.Redirect(downloadUrl);
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning(ex, "Could not resolve the latest desktop installer.");
        return Results.Redirect(releasesPage);
    }
}).AllowAnonymous().RequireRateLimiting("api");

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

// Exposto para o projeto de testes (WebApplicationFactory<Program>).
public partial class Program;

