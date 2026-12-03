using Onda.Models;
using Xunit;

namespace Onda.Tests;

public sealed class ModerationHandoffTests
{
    private const string Password = "cafe-com-pao-123";

    private static string NewGuest() => Guid.NewGuid().ToString("N");

    [Fact]
    public void Handoff_TransfersTheIdentityAndSkipsThePassword()
    {
        using var ctx = new OndaTestContext();
        var owner = NewGuest();
        var guest = NewGuest();
        var created = ctx.Rooms.CreateRoom("Privada", Password, owner, "Dono");
        ctx.Rooms.JoinRoom(created.RoomCode, owner, 0, "Dono", null);
        var joined = ctx.Rooms.JoinRoom(created.RoomCode, guest, 2, "Visitante", Password);
        Assert.Equal(JoinRoomStatus.Success, joined.Status);

        var handoff = ctx.Rooms.CreateHandoffToken(created.RoomCode, guest);
        Assert.True(handoff.Success, handoff.Error);

        var desktopGuest = NewGuest();
        var redeemed = ctx.Rooms.RedeemHandoffToken(created.RoomCode, handoff.Token, desktopGuest);

        Assert.True(redeemed.Success, redeemed.Error);
        Assert.Equal("Visitante", redeemed.Name);
        Assert.Equal(2, redeemed.AvatarTone);

        // A sessão antiga fica revogada.
        var oldSession = ctx.Rooms.JoinRoom(created.RoomCode, guest, 2, "Visitante", Password);
        Assert.Equal(JoinRoomStatus.InvalidInput, oldSession.Status);
        Assert.Contains("transferida", oldSession.Error);

        // O novo dispositivo entra sem repetir a senha.
        var desktop = ctx.Rooms.JoinRoom(created.RoomCode, desktopGuest, 2, "Visitante", null);
        Assert.Equal(JoinRoomStatus.Success, desktop.Status);
    }

    [Fact]
    public void Handoff_TokenIsSingleUse()
    {
        using var ctx = new OndaTestContext();
        var guest = NewGuest();
        var created = ctx.Rooms.CreateRoom("Aberta", null, NewGuest(), "Dono");
        ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", null);

        var handoff = ctx.Rooms.CreateHandoffToken(created.RoomCode, guest);
        Assert.True(handoff.Success, handoff.Error);
        Assert.True(ctx.Rooms.RedeemHandoffToken(created.RoomCode, handoff.Token, NewGuest()).Success);

        var second = ctx.Rooms.RedeemHandoffToken(created.RoomCode, handoff.Token, NewGuest());
        Assert.False(second.Success);
    }

    [Fact]
    public void Handoff_ExpiresAfterItsLifetime()
    {
        using var ctx = new OndaTestContext();
        var guest = NewGuest();
        var created = ctx.Rooms.CreateRoom("Aberta", null, NewGuest(), "Dono");
        ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", null);
        var handoff = ctx.Rooms.CreateHandoffToken(created.RoomCode, guest);

        ctx.Clock.Advance(TimeSpan.FromMinutes(6));

        var redeemed = ctx.Rooms.RedeemHandoffToken(created.RoomCode, handoff.Token, NewGuest());
        Assert.False(redeemed.Success);
        Assert.Contains("expirou", redeemed.Error);
    }

    [Fact]
    public void Ban_BlocksTheDeviceAndExpires()
    {
        using var ctx = new OndaTestContext();
        var owner = NewGuest();
        var guest = NewGuest();
        const string device = "device-teste";
        var created = ctx.Rooms.CreateRoom("Aberta", null, owner, "Dono");
        ctx.Rooms.JoinRoom(created.RoomCode, owner, 0, "Dono", null);
        ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", null, device);

        Assert.True(ctx.Rooms.BanParticipant(
            created.RoomCode, owner, guest, "teste", durationMinutes: 60, out var ban, out var error),
            error);
        Assert.NotNull(ban);
        Assert.NotNull(ctx.Rooms.GetActiveBan(created.RoomCode, device));

        // Outro cookie no mesmo dispositivo continua banido.
        var blocked = ctx.Rooms.JoinRoom(created.RoomCode, NewGuest(), 0, "Outro", null, device);
        Assert.Equal(JoinRoomStatus.Banned, blocked.Status);

        ctx.Clock.Advance(TimeSpan.FromMinutes(61));

        Assert.Null(ctx.Rooms.GetActiveBan(created.RoomCode, device));
        var allowed = ctx.Rooms.JoinRoom(created.RoomCode, NewGuest(), 0, "Outro", null, device);
        Assert.Equal(JoinRoomStatus.Success, allowed.Status);
    }

    [Fact]
    public void Ban_ForgetsTheStoredPasswordEvenAfterItExpires()
    {
        using var ctx = new OndaTestContext();
        var owner = NewGuest();
        var guest = NewGuest();
        const string device = "device-senha";
        var created = ctx.Rooms.CreateRoom("Privada", Password, owner, "Dono");
        ctx.Rooms.JoinRoom(created.RoomCode, owner, 0, "Dono", null);
        Assert.Equal(JoinRoomStatus.Success,
            ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", Password, device).Status);

        Assert.True(ctx.Rooms.BanParticipant(
            created.RoomCode, owner, guest, "teste", durationMinutes: 5, out _, out var error),
            error);

        ctx.Clock.Advance(TimeSpan.FromMinutes(6));

        var rejoin = ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", null, device);
        Assert.Equal(JoinRoomStatus.WrongPassword, rejoin.Status);
    }

    [Fact]
    public void RemoveBan_AllowsTheDeviceBack()
    {
        using var ctx = new OndaTestContext();
        var owner = NewGuest();
        var guest = NewGuest();
        const string device = "device-remover";
        var created = ctx.Rooms.CreateRoom("Aberta", null, owner, "Dono");
        ctx.Rooms.JoinRoom(created.RoomCode, owner, 0, "Dono", null);
        ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", null, device);
        Assert.True(ctx.Rooms.BanParticipant(
            created.RoomCode, owner, guest, "teste", durationMinutes: null, out var ban, out var banError),
            banError);

        var bans = ctx.Rooms.GetBans(created.RoomCode, owner);
        Assert.Contains(bans, item => item.ExpiresAt is null);

        Assert.True(ctx.Rooms.RemoveBan(created.RoomCode, owner, bans[0].Id, out var removeError), removeError);

        var allowed = ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", null, device);
        Assert.Equal(JoinRoomStatus.Success, allowed.Status);
    }

    [Fact]
    public void Chat_PersistsAcrossRestarts()
    {
        using var ctx = new OndaTestContext();
        var guest = NewGuest();
        var created = ctx.Rooms.CreateRoom("Chat", null, NewGuest(), "Dono");
        ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", null);

        Assert.True(ctx.Rooms.SendChatMessage(created.RoomCode, guest, "primeira mensagem", out var firstError), firstError);
        ctx.Clock.Advance(TimeSpan.FromMilliseconds(300));
        Assert.True(ctx.Rooms.SendChatMessage(created.RoomCode, guest, "segunda mensagem", out var secondError), secondError);

        ctx.Restart();

        var snapshot = ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", null);
        Assert.Equal(JoinRoomStatus.Success, snapshot.Status);
        Assert.NotNull(snapshot.Room);

        var bodies = snapshot.Room!.Messages.Select(message => message.Text).ToArray();
        Assert.Contains("primeira mensagem", bodies);
        Assert.Contains("segunda mensagem", bodies);
    }

    [Fact]
    public void Rename_UpdatesTheParticipantName()
    {
        using var ctx = new OndaTestContext();
        var guest = NewGuest();
        var created = ctx.Rooms.CreateRoom("Nomes", null, NewGuest(), "Dono");
        ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Visitante", null);

        Assert.True(ctx.Rooms.RenameParticipant(created.RoomCode, guest, "Novo nome", out var error), error);

        var snapshot = ctx.Rooms.JoinRoom(created.RoomCode, guest, 0, "Novo nome", null);
        Assert.Equal(JoinRoomStatus.Success, snapshot.Status);
        Assert.Contains(snapshot.Room!.Participants, participant => participant.Name == "Novo nome");
    }
}
