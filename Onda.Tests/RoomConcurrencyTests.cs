using Onda.Models;
using Xunit;

namespace Onda.Tests;

public sealed class RoomConcurrencyTests
{
    [Fact]
    public async Task ConcurrentJoins_KeepAllParticipants()
    {
        using var context = new OndaTestContext(maxParticipants: 8);
        var created = context.Rooms.CreateRoom("Concorrência", null, "owner", "Dono");
        Assert.True(created.Success, created.Error);

        var joins = Enumerable.Range(0, 8)
            .Select(index => Task.Run(() =>
                context.Rooms.JoinRoom(
                    created.RoomCode,
                    $"guest-{index}",
                    index % 6,
                    $"Convidado {index}",
                    null)))
            .ToArray();

        var results = await Task.WhenAll(joins);

        Assert.All(results, result => Assert.Equal(JoinRoomStatus.Success, result.Status));
        var snapshot = context.Rooms.GetSnapshot(created.RoomCode);
        Assert.NotNull(snapshot);
        Assert.Equal(8, snapshot.Participants.Count);
    }

    [Fact]
    public async Task ConcurrentChatAndPresence_DoNotLoseMessages()
    {
        using var context = new OndaTestContext();
        var created = context.Rooms.CreateRoom("Chat concorrente", null, "owner", "Dono");
        for (var index = 0; index < 6; index++)
        {
            Assert.Equal(
                JoinRoomStatus.Success,
                context.Rooms.JoinRoom(created.RoomCode, $"guest-{index}", 0, $"Visitante {index}", null).Status);
        }

        var tasks = Enumerable.Range(0, 6)
            .Select(index => Task.Run(() =>
                context.Rooms.SendChatMessage(
                    created.RoomCode,
                    $"guest-{index}",
                    $"mensagem {index}",
                    out _)))
            .ToArray();

        var results = await Task.WhenAll(tasks);

        Assert.All(results, Assert.True);
        var messages = context.Rooms.GetChatMessages(created.RoomCode);
        Assert.Equal(6, messages.Count(message => !message.IsSystem));
    }
}
