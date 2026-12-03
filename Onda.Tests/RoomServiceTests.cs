using Onda.Models;
using Xunit;

namespace Onda.Tests;

public sealed class RoomServiceTests
{
    private const string Password = "cafe-com-pao-123";

    private static string NewGuest() => Guid.NewGuid().ToString("N");

    [Fact]
    public void CreateRoom_OpenRoom_JoinsWithoutPassword()
    {
        using var ctx = new OndaTestContext();
        var owner = NewGuest();
        var guest = NewGuest();

        var created = ctx.Rooms.CreateRoom("Sala aberta", null, owner, "Dono");
        Assert.True(created.Success);
        Assert.False(string.IsNullOrWhiteSpace(created.RoomCode));

        var joined = ctx.Rooms.JoinRoom(created.RoomCode, guest, 1, "Visitante", null);

        Assert.Equal(JoinRoomStatus.Success, joined.Status);
        Assert.NotNull(joined.Room);
        Assert.False(string.IsNullOrWhiteSpace(joined.PresenceToken));
    }

    [Fact]
    public void JoinRoom_PasswordRoom_RequiresThePassword()
    {
        using var ctx = new OndaTestContext();
        var created = ctx.Rooms.CreateRoom("Privada", Password, NewGuest(), "Dono");
        var guest = NewGuest();

        var wrong = ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", "senha-errada-1");
        Assert.Equal(JoinRoomStatus.WrongPassword, wrong.Status);

        var right = ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", Password);
        Assert.Equal(JoinRoomStatus.Success, right.Status);
    }

    [Fact]
    public void JoinRoom_RemembersPasswordAfterRestart()
    {
        using var ctx = new OndaTestContext();
        var created = ctx.Rooms.CreateRoom("Privada", Password, NewGuest(), "Dono");
        var guest = NewGuest();

        Assert.Equal(JoinRoomStatus.Success,
            ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", Password).Status);

        ctx.Restart();

        var rejoin = ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", null);
        Assert.Equal(JoinRoomStatus.Success, rejoin.Status);
    }

    [Fact]
    public void JoinRoom_DoesNotRememberPasswordForAnotherGuest()
    {
        using var ctx = new OndaTestContext();
        var created = ctx.Rooms.CreateRoom("Privada", Password, NewGuest(), "Dono");
        var guest = NewGuest();

        Assert.Equal(JoinRoomStatus.Success,
            ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", Password).Status);

        ctx.Restart();

        var stranger = ctx.Rooms.JoinRoom(created.RoomCode, NewGuest(), 0, "Outro", null);
        Assert.Equal(JoinRoomStatus.WrongPassword, stranger.Status);
    }

    [Fact]
    public void JoinRoom_LocksAfterFiveWrongPasswords()
    {
        using var ctx = new OndaTestContext();
        var created = ctx.Rooms.CreateRoom("Privada", Password, NewGuest(), "Dono");
        var guest = NewGuest();

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var failure = ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", "errada-0000");
            Assert.Equal(JoinRoomStatus.WrongPassword, failure.Status);
        }

        var locked = ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", Password);
        Assert.Equal(JoinRoomStatus.WrongPassword, locked.Status);
        Assert.Contains("Muitas tentativas", locked.Error);

        ctx.Clock.Advance(TimeSpan.FromSeconds(31));

        var unlocked = ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", Password);
        Assert.Equal(JoinRoomStatus.Success, unlocked.Status);
    }

    [Fact]
    public void JoinRoom_AutomaticRetryWithoutPassword_DoesNotLockTheRoom()
    {
        using var ctx = new OndaTestContext();
        var created = ctx.Rooms.CreateRoom("Privada", Password, NewGuest(), "Dono");
        var guest = NewGuest();

        // Reentradas automáticas (gate ainda não preenchido) não podem contar como falha.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var retry = ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", null);
            Assert.Equal(JoinRoomStatus.WrongPassword, retry.Status);
        }

        var joined = ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", Password);
        Assert.Equal(JoinRoomStatus.Success, joined.Status);
    }

    [Fact]
    public void JoinRoom_RejectsWhenRoomIsFull()
    {
        using var ctx = new OndaTestContext(maxParticipants: 2);
        var owner = NewGuest();
        var created = ctx.Rooms.CreateRoom("Pequena", null, owner, "Dono");

        Assert.Equal(JoinRoomStatus.Success,
            ctx.Rooms.JoinRoom(created.RoomCode, owner, 0, "Dono", null).Status);
        Assert.Equal(JoinRoomStatus.Success,
            ctx.Rooms.JoinRoom(created.RoomCode, NewGuest(), 0, "Um", null).Status);

        var third = ctx.Rooms.JoinRoom(created.RoomCode, NewGuest(), 0, "Dois", null);

        Assert.Equal(JoinRoomStatus.Full, third.Status);
    }

    [Fact]
    public void SendChatMessage_ThrottlesBurstsOutsideTheWindow()
    {
        using var ctx = new OndaTestContext();
        var created = ctx.Rooms.CreateRoom("Chat", null, NewGuest(), "Dono");
        var guest = NewGuest();
        ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", null);

        for (var index = 0; index < 12; index++)
        {
            Assert.True(ctx.Rooms.SendChatMessage(created.RoomCode, guest, $"mensagem {index}", out var error), error);
            ctx.Clock.Advance(TimeSpan.FromMilliseconds(200));
        }

        var blocked = ctx.Rooms.SendChatMessage(created.RoomCode, guest, "mensagem 13", out var throttleError);

        Assert.False(blocked);
        Assert.Contains("rápido demais", throttleError);
    }

    [Fact]
    public void PresenceToken_IsOnlyValidForItsGuest()
    {
        using var ctx = new OndaTestContext();
        var created = ctx.Rooms.CreateRoom("Presença", null, NewGuest(), "Dono");
        var guest = NewGuest();
        var joined = ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", null);

        Assert.True(ctx.Rooms.IsPresenceTokenValid(created.RoomCode, guest, joined.PresenceToken));
        Assert.False(ctx.Rooms.IsPresenceTokenValid(created.RoomCode, guest, "token-falso"));
        Assert.False(ctx.Rooms.IsPresenceTokenValid(created.RoomCode, NewGuest(), joined.PresenceToken));
    }

    [Fact]
    public void KickParticipant_ForgetsTheStoredPassword()
    {
        using var ctx = new OndaTestContext();
        var owner = NewGuest();
        var guest = NewGuest();
        var created = ctx.Rooms.CreateRoom("Privada", Password, owner, "Dono");
        ctx.Rooms.JoinRoom(created.RoomCode, owner, 0, "Dono", null);
        Assert.Equal(JoinRoomStatus.Success,
            ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", Password).Status);

        Assert.True(ctx.Rooms.KickParticipant(created.RoomCode, owner, guest, "teste", out var error), error);

        var rejoin = ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", null);
        Assert.Equal(JoinRoomStatus.WrongPassword, rejoin.Status);
    }

    [Fact]
    public void ExplicitExit_ForgetsTheStoredPassword()
    {
        using var ctx = new OndaTestContext();
        var created = ctx.Rooms.CreateRoom("Privada", Password, NewGuest(), "Dono");
        var guest = NewGuest();
        Assert.Equal(JoinRoomStatus.Success,
            ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", Password).Status);

        ctx.Rooms.RevokeRoomAccess(created.RoomCode, guest);
        ctx.Rooms.LeaveRoom(created.RoomCode, guest);

        var rejoin = ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", null);
        Assert.Equal(JoinRoomStatus.WrongPassword, rejoin.Status);
    }

    [Fact]
    public void PurgeStale_RemovesParticipantAfterInactivity()
    {
        using var ctx = new OndaTestContext();
        var created = ctx.Rooms.CreateRoom("Presença", null, NewGuest(), "Dono");
        var guest = NewGuest();
        ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", null);

        ctx.Clock.Advance(TimeSpan.FromMinutes(3));
        ctx.Rooms.PurgeStale();

        Assert.Equal(0, ctx.Rooms.GetRoomInfo(created.RoomCode, guest)!.ParticipantCount);
    }

    [Fact]
    public void PurgeStale_RemovesParticipantWithoutClientHeartbeat()
    {
        using var ctx = new OndaTestContext();
        var created = ctx.Rooms.CreateRoom("Presença", null, NewGuest(), "Dono");
        var guest = NewGuest();
        ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", null);

        // O laço do circuito mantém LastSeen fresco, mas o cliente não manda heartbeat.
        for (var tick = 0; tick < 12; tick++)
        {
            ctx.Clock.Advance(TimeSpan.FromSeconds(30));
            ctx.Rooms.Touch(created.RoomCode, guest);
        }

        ctx.Rooms.PurgeStale();

        Assert.Equal(0, ctx.Rooms.GetRoomInfo(created.RoomCode, guest)!.ParticipantCount);
    }

    [Fact]
    public void PurgeStale_KeepsParticipantWithClientHeartbeat()
    {
        using var ctx = new OndaTestContext();
        var created = ctx.Rooms.CreateRoom("Presença", null, NewGuest(), "Dono");
        var guest = NewGuest();
        ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", null);

        ctx.Clock.Advance(TimeSpan.FromMinutes(4));
        ctx.Rooms.TouchFromClient(created.RoomCode, guest);
        ctx.Clock.Advance(TimeSpan.FromMinutes(1));
        ctx.Rooms.PurgeStale();

        Assert.Equal(1, ctx.Rooms.GetRoomInfo(created.RoomCode, guest)!.ParticipantCount);
    }

    [Fact]
    public void RoomAccess_ExpiresAfterItsLifetime()
    {
        using var ctx = new OndaTestContext();
        var owner = NewGuest();
        var guest = NewGuest();
        var created = ctx.Rooms.CreateRoom("Privada", Password, owner, "Dono");
        ctx.Rooms.JoinRoom(created.RoomCode, owner, 0, "Dono", null);
        Assert.Equal(JoinRoomStatus.Success,
            ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", Password).Status);

        ctx.Rooms.LeaveRoom(created.RoomCode, guest);

        ctx.Clock.Advance(Onda.Services.RoomService.RoomAccessLifetime + TimeSpan.FromDays(1));
        ctx.Rooms.TouchFromClient(created.RoomCode, owner);
        ctx.Rooms.PurgeStale();

        var rejoin = ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", null);
        Assert.Equal(JoinRoomStatus.WrongPassword, rejoin.Status);
    }
}
