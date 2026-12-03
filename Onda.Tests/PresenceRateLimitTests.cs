using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Onda.Models;
using Onda.Services;
using Xunit;

namespace Onda.Tests;

public sealed class PresenceRateLimitFactory : WebApplicationFactory<Program>
{
    private readonly string _databasePath = Path.Combine(
        Path.GetTempPath(),
        "onda-rate-limit-tests",
        Guid.NewGuid().ToString("N"),
        "onda.db");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);

        builder.UseContentRoot(FindRepositoryRoot());
        builder.UseSetting("Storage:DatabasePath", _databasePath);
        // O backup não precisa rodar durante os testes de HTTP.
        builder.UseSetting("Storage:BackupIntervalHours", "0");
        builder.UseSetting("Security:RequirePresenceToken", "true");
        builder.UseSetting("Security:PresenceParticipantPerMinute", "2");
        builder.UseSetting("Security:PresenceIpPerMinute", "1000");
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

public sealed class PresenceRateLimitTests(PresenceRateLimitFactory factory)
    : IClassFixture<PresenceRateLimitFactory>
{
    [Fact]
    public async Task Heartbeat_LimitsEachParticipantTokenSeparately()
    {
        var rooms = factory.Services.GetRequiredService<RoomService>();
        var owner = NewGuest();
        var created = rooms.CreateRoom("Limite de presença", null, owner, "Dono");
        Assert.True(created.Success);
        Assert.False(string.IsNullOrWhiteSpace(created.RoomCode));

        var firstGuest = NewGuest();
        var firstJoin = rooms.JoinRoom(created.RoomCode, firstGuest, 0, "Visitante 1", null);
        Assert.Equal(JoinRoomStatus.Success, firstJoin.Status);
        Assert.False(string.IsNullOrWhiteSpace(firstJoin.PresenceToken));

        // Sem cookie: o teste autentica pelo token, como o app nativo.
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            HandleCookies = false
        });
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var response = await SendHeartbeatAsync(
                client,
                created.RoomCode!,
                firstGuest,
                firstJoin.PresenceToken!);

            if (attempt <= 2)
            {
                Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            }
            else
            {
                // Mesmo IP, mas o token é o balde: o terceiro heartbeat estoura.
                Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
            }
        }

        var uppercaseVariant = await SendHeartbeatAsync(
            client,
            created.RoomCode!.ToUpperInvariant(),
            firstGuest,
            firstJoin.PresenceToken!);

        // O código é normalizado: outra grafia não cria um balde novo.
        Assert.Equal(HttpStatusCode.TooManyRequests, uppercaseVariant.StatusCode);

        var secondGuest = NewGuest();
        var secondJoin = rooms.JoinRoom(created.RoomCode, secondGuest, 1, "Visitante 2", null);
        Assert.Equal(JoinRoomStatus.Success, secondJoin.Status);

        var otherUser = await SendHeartbeatAsync(
            client,
            created.RoomCode!,
            secondGuest,
            secondJoin.PresenceToken!);

        // O limite de um participante não afeta o outro, mesmo atrás do mesmo IP.
        Assert.Equal(HttpStatusCode.NoContent, otherUser.StatusCode);
    }

    private static async Task<HttpResponseMessage> SendHeartbeatAsync(
        HttpClient client,
        string roomId,
        string guestId,
        string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/presence/heartbeat")
        {
            Content = JsonContent.Create(new { roomId, guestId })
        };
        request.Headers.Add(PresenceEndpoints.TokenHeader, token);
        return await client.SendAsync(request);
    }

    private static string NewGuest() => Guid.NewGuid().ToString("N");
}
