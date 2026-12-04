using Microsoft.Extensions.Logging.Abstractions;
using Onda.Services;
using Xunit;

namespace Onda.Tests;

public sealed class RoomChatServiceTests
{
    private static (RoomChatService Chat, RoomState Room, ParticipantState Participant, DateTimeOffset Now) Create(
        OndaTestContext context)
    {
        var created = context.Rooms.CreateRoom("Chat", null, "dono", "Dono");
        var now = context.Clock.GetUtcNow();
        var room = new RoomState
        {
            Id = created.RoomCode!,
            Name = "Chat",
            OwnerId = "dono",
            OwnerName = "Dono",
            CreatedAt = now,
            LastActivityAt = now,
            MaxParticipants = 8
        };
        var participant = new ParticipantState
        {
            Id = "g1",
            Name = "Convidado",
            AvatarTone = 0,
            JoinedAt = now,
            LastSeen = now,
            LastClientSeen = now,
            PresenceToken = "token"
        };
        room.Participants[participant.Id] = participant;
        var chat = new RoomChatService(context.Store, context.Clock, NullLogger<RoomChatService>.Instance);
        return (chat, room, participant, now);
    }

    [Fact]
    public void BlockedChat_IsRejected()
    {
        using var context = new OndaTestContext();
        var (chat, room, participant, now) = Create(context);
        participant.ChatBlocked = true;

        var result = chat.TrySend(room, participant.Id, "oi", now);

        Assert.Equal(ChatSendStatus.Rejected, result.Status);
        Assert.Contains("bloqueou", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Burst_IsLimitedToTwelveMessagesPerWindow()
    {
        using var context = new OndaTestContext();
        var (chat, room, participant, now) = Create(context);

        for (var index = 0; index < 12; index++)
        {
            var result = chat.TrySend(room, participant.Id, $"mensagem {index}", now.AddMilliseconds(index * 200));
            Assert.Equal(ChatSendStatus.Sent, result.Status);
        }

        var blocked = chat.TrySend(room, participant.Id, "mensagem 13", now.AddMilliseconds(2500));
        Assert.Equal(ChatSendStatus.Rejected, blocked.Status);
        Assert.Contains("rápido", blocked.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SystemMessage_IsPersistedAndReadable()
    {
        using var context = new OndaTestContext();
        var (chat, room, participant, now) = Create(context);

        Assert.True(chat.TrySend(room, participant.Id, "olá", now).Status == ChatSendStatus.Sent);
        Assert.True(chat.AddSystemMessage(room, "alguém entrou"));

        var messages = chat.GetMessages(room.Id);
        Assert.Contains(messages, message => message.Text == "olá");
        Assert.Contains(messages, message => message.Text == "alguém entrou" && message.IsSystem);
    }
}
