using Microsoft.Extensions.Logging.Abstractions;
using Onda.Services;
using Xunit;

namespace Onda.Tests;

public sealed class RoomModerationServiceTests
{
    private static (RoomModerationService Moderation, RoomState Room, ParticipantState Owner, ParticipantState Target, DateTimeOffset Now)
        Create(OndaTestContext context)
    {
        var created = context.Rooms.CreateRoom("Moderação", null, "owner", "Dono");
        var now = context.Clock.GetUtcNow();
        var room = new RoomState
        {
            Id = created.RoomCode!,
            Name = "Moderação",
            OwnerId = "owner",
            OwnerName = "Dono",
            CreatedAt = now,
            LastActivityAt = now,
            MaxParticipants = 8
        };
        var owner = new ParticipantState
        {
            Id = "owner",
            Name = "Dono",
            AvatarTone = 0,
            JoinedAt = now,
            LastSeen = now,
            LastClientSeen = now
        };
        var target = new ParticipantState
        {
            Id = "guest",
            Name = "Visitante",
            AvatarTone = 1,
            JoinedAt = now,
            LastSeen = now,
            LastClientSeen = now,
            DeviceId = "device-1"
        };
        room.Participants[owner.Id] = owner;
        room.Participants[target.Id] = target;

        var chat = new RoomChatService(context.Store, context.Clock, NullLogger<RoomChatService>.Instance);
        var passwords = new RoomPasswordService(context.Store, context.Clock, NullLogger<RoomPasswordService>.Instance);
        var moderation = new RoomModerationService(
            context.Store,
            chat,
            passwords,
            context.Clock,
            NullLogger<RoomModerationService>.Instance);

        return (moderation, room, owner, target, now);
    }

    [Fact]
    public void SetBlock_All_BlocksMediaChatAndWritesSystemMessage()
    {
        using var context = new OndaTestContext();
        var (moderation, room, _, target, now) = Create(context);

        var result = moderation.SetBlock(room, "owner", "guest", "all", blocked: true, now);

        Assert.True(result.Success);
        Assert.True(result.RoomChanged);
        Assert.True(target.MicBlocked);
        Assert.True(target.CameraBlocked);
        Assert.True(target.ScreenBlocked);
        Assert.True(target.ChatBlocked);
        Assert.True(target.ScreenAudioBlocked);
        Assert.False(target.MicOn);
    }

    [Fact]
    public void Kick_RemovesParticipantAndSetsNotice()
    {
        using var context = new OndaTestContext();
        var (moderation, room, _, _, now) = Create(context);

        var result = moderation.Kick(room, "owner", "guest", "teste", now);

        Assert.True(result.Success);
        Assert.False(room.Participants.ContainsKey("guest"));
        var notice = moderation.TakeNotice(room.Id, "guest");
        Assert.NotNull(notice);
        Assert.Equal("kick", notice.Kind);
        Assert.Equal("teste", notice.Reason);
    }

    [Fact]
    public void Ban_PersistsAndCanBeRemoved()
    {
        using var context = new OndaTestContext();
        var (moderation, room, _, _, now) = Create(context);

        var result = moderation.Ban(room, "owner", "guest", "motivo", durationMinutes: 60, now);

        Assert.True(result.Success);
        Assert.NotNull(result.Ban);
        Assert.NotNull(moderation.GetActiveBan(room.Id, "device-1", now));
        Assert.False(room.Participants.ContainsKey("guest"));

        var bans = moderation.GetBans(room.Id, now);
        Assert.Single(bans);
        Assert.True(moderation.RemoveBan(room, "owner", bans[0].Id, now).Success);
        Assert.Null(moderation.GetActiveBan(room.Id, "device-1", now));
    }

    [Fact]
    public void TransferOwnership_ChangesOwnerAndNotifiesRoom()
    {
        using var context = new OndaTestContext();
        var (moderation, room, _, target, now) = Create(context);

        var result = moderation.TransferOwnership(room, "owner", "guest", now);

        Assert.True(result.Success);
        Assert.True(result.RoomChanged);
        Assert.True(result.LobbyChanged);
        Assert.Equal(target.Id, room.OwnerId);
        Assert.Equal(target.Name, room.OwnerName);
    }
}
