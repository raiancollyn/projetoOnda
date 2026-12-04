using Microsoft.Extensions.Logging.Abstractions;
using Onda.Models;
using Onda.Services;
using Xunit;

namespace Onda.Tests;

public sealed class RoomLifecycleServiceTests
{
    private static (RoomLifecycleService Lifecycle, RoomPasswordService Passwords, OndaTestContext Context) Create()
    {
        var context = new OndaTestContext();
        var passwords = new RoomPasswordService(context.Store, context.Clock, NullLogger<RoomPasswordService>.Instance);
        var presence = new RoomPresenceService(context.Clock);
        var chat = new RoomChatService(context.Store, context.Clock, NullLogger<RoomChatService>.Instance);
        var moderation = new RoomModerationService(
            context.Store,
            chat,
            passwords,
            context.Clock,
            NullLogger<RoomModerationService>.Instance);
        var lifecycle = new RoomLifecycleService(
            context.Store,
            passwords,
            presence,
            chat,
            moderation,
            context.Media,
            context.Clock,
            NullLogger<RoomLifecycleService>.Instance);
        return (lifecycle, passwords, context);
    }

    [Fact]
    public void CreateRoom_PersistsAndCanBeLoadedAgain()
    {
        var (lifecycle, _, context) = Create();
        using var _ = context;

        var created = lifecycle.CreateRoom("Sala nova", null, "owner", "Dono", context.Clock.GetUtcNow());

        Assert.True(created.Success, created.Error);
        Assert.NotNull(lifecycle.Ensure(created.RoomCode!));
        Assert.True(lifecycle.TryGet(created.RoomCode!, out var room));
        Assert.Equal("Sala nova", room.Name);
        Assert.Empty(lifecycle.GetActiveRooms());
    }

    [Fact]
    public void JoinAndLeave_UpdateParticipantsAndEmptyState()
    {
        var (lifecycle, _, context) = Create();
        using var _ = context;
        var now = context.Clock.GetUtcNow();
        var created = lifecycle.CreateRoom("Sala", null, "owner", "Dono", now);
        Assert.True(created.Success, created.Error);
        var room = lifecycle.Ensure(created.RoomCode!)!;

        var joined = lifecycle.Join(room, room.Id, "guest", "Visitante", 1, null, null, null, now);

        Assert.Equal(JoinRoomStatus.Success, joined.Result.Status);
        Assert.True(joined.Changed);
        Assert.True(room.Participants.ContainsKey("guest"));
        Assert.Single(lifecycle.GetActiveRooms());

        var left = lifecycle.Leave(room, "guest", now);

        Assert.True(left.Success);
        Assert.True(left.Changed);
        Assert.Empty(room.Participants);
        Assert.NotNull(room.EmptySince);
    }

    [Fact]
    public void Join_WithPasswordStoresAccessForTheNextAttempt()
    {
        var (lifecycle, passwords, context) = Create();
        using var _ = context;
        var now = context.Clock.GetUtcNow();
        var created = lifecycle.CreateRoom("Sala protegida", "senha12345", "owner", "Dono", now);
        Assert.True(created.Success, created.Error);
        var room = lifecycle.Ensure(created.RoomCode!)!;

        var snapshot = passwords.Prepare("senha12345", room.PasswordSalt, room.PasswordHash);
        var joined = lifecycle.Join(room, room.Id, "guest", "Visitante", 0, "senha12345", null, snapshot, now);

        Assert.Equal(JoinRoomStatus.Success, joined.Result.Status);
        Assert.True(passwords.HasAccess(room.Id, room.PasswordHash, "guest"));
    }

    [Fact]
    public void Snapshot_IncludesJoinedParticipants()
    {
        var (lifecycle, _, context) = Create();
        using var _ = context;
        var now = context.Clock.GetUtcNow();
        var created = lifecycle.CreateRoom("Sala", null, "owner", "Dono", now);
        var room = lifecycle.Ensure(created.RoomCode!)!;
        lifecycle.Join(room, room.Id, "guest", "Visitante", 1, null, null, null, now);

        var view = lifecycle.ToView(room, includeMessages: true);

        Assert.Equal(room.Id, view.Id);
        Assert.Contains(view.Participants, participant => participant.Id == "guest");
        Assert.Contains(view.Messages, message => message.IsSystem && message.Text.Contains("Visitante"));
    }
}
