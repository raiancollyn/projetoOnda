using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Onda.Tests;

public class OndaWebFactory : WebApplicationFactory<Program>
{
    private readonly string _databasePath = Path.Combine(
        Path.GetTempPath(),
        "onda-web-tests",
        Guid.NewGuid().ToString("N"),
        "onda.db");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);

        builder.UseContentRoot(FindRepositoryRoot());
        builder.UseSetting("Storage:DatabasePath", _databasePath);
        builder.UseSetting("Security:RequirePresenceToken", "true");
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Onda.csproj")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? AppContext.BaseDirectory;
    }
}

/// <summary>Roda o app como produção para validar headers que só existem lá.</summary>
public sealed class ProductionOndaWebFactory : OndaWebFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseEnvironment("Production");
    }
}

public sealed class WebSecurityTests(OndaWebFactory factory) : IClassFixture<OndaWebFactory>
{
    [Fact]
    public async Task Health_ReturnsOk()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"status\":\"ok\"", body);
        Assert.Contains("\"chatStorage\":\"sqlite\"", body);
    }

    [Fact]
    public async Task Home_SendsTheSecurityHeaders()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("same-origin", response.Headers.GetValues("Referrer-Policy").Single());

        // O Blazor acrescenta um segundo cabeçalho CSP (frame-ancestors 'self'),
        // então os valores precisam ser lidos em conjunto.
        var policies = string.Join("; ", response.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("frame-ancestors 'none'", policies);
        Assert.Contains("script-src 'self'", policies);
        Assert.Contains("wasm-unsafe-eval", policies);

        // Em Development a política é aplicada, não apenas reportada.
        Assert.False(response.Headers.Contains("Content-Security-Policy-Report-Only"));
    }

    [Fact]
    public async Task Production_SendsHstsForOneYear()
    {
        using var production = new ProductionOndaWebFactory();
        using var client = production.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://onda.test")
        });

        using var response = await client.GetAsync("/health");

        Assert.True(response.IsSuccessStatusCode);
        Assert.Equal(
            "max-age=31536000",
            response.Headers.GetValues("Strict-Transport-Security").Single());
    }

    [Fact]
    public async Task PresenceHeartbeat_WithoutIdentity_IsUnauthorized()
    {
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/presence/heartbeat",
            new { roomId = "zzzzzz", guestId = "sem-identidade" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task RoomExists_ReturnsTheExistenceFlag()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/rooms/zzzzzz/exists");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"exists\":false", body);
    }
}
