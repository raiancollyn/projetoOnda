using System.Text;
using Onda.Models;
using Onda.Services;
using Xunit;

namespace Onda.Tests;

public sealed class RoomInteractionTests
{
    private static string NewGuest() => Guid.NewGuid().ToString("N");

    private static (string Code, string Owner) CreateJoinedRoom(
        OndaTestContext ctx,
        string? password = null)
    {
        var owner = NewGuest();
        var created = ctx.Rooms.CreateRoom("Sala interações", password, owner, "Dono");
        Assert.True(created.Success);
        Assert.Equal(
            JoinRoomStatus.Success,
            ctx.Rooms.JoinRoom(created.RoomCode, owner, 0, "Dono", password).Status);
        return (created.RoomCode!, owner);
    }

    [Fact]
    public void LockedRoom_BlocksNewGuestsButAllowsOwnerAndExistingGuests()
    {
        using var ctx = new OndaTestContext();
        var (code, owner) = CreateJoinedRoom(ctx);
        var guest = NewGuest();
        Assert.Equal(
            JoinRoomStatus.Success,
            ctx.Rooms.JoinRoom(code, guest, 1, "Visitante", null).Status);

        Assert.True(ctx.Rooms.SetLocked(code, owner, true, out var error));
        Assert.Null(error);

        var blocked = NewGuest();
        Assert.Equal(JoinRoomStatus.Locked, ctx.Rooms.JoinRoom(code, blocked, 2, "Atrasado", null).Status);

        // Quem já está dentro continua dentro.
        Assert.Equal(JoinRoomStatus.Success, ctx.Rooms.JoinRoom(code, guest, 1, "Visitante", null).Status);
        Assert.Equal(JoinRoomStatus.Success, ctx.Rooms.JoinRoom(code, owner, 0, "Dono", null).Status);

        Assert.True(ctx.Rooms.SetLocked(code, owner, false, out _));
        Assert.Equal(
            JoinRoomStatus.Success,
            ctx.Rooms.JoinRoom(code, blocked, 2, "Atrasado", null).Status);
    }

    [Fact]
    public void LockedRoom_OnlyOwnerCanToggle()
    {
        using var ctx = new OndaTestContext();
        var (code, _) = CreateJoinedRoom(ctx);
        var guest = NewGuest();
        ctx.Rooms.JoinRoom(code, guest, 1, "Visitante", null);

        Assert.False(ctx.Rooms.SetLocked(code, guest, true, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void LockedRoom_SurvivesRestart()
    {
        using var ctx = new OndaTestContext();
        var (code, owner) = CreateJoinedRoom(ctx);
        Assert.True(ctx.Rooms.SetLocked(code, owner, true, out _));

        ctx.Restart();

        Assert.Equal(JoinRoomStatus.Locked,
            ctx.Rooms.JoinRoom(code, NewGuest(), 0, "Outro", null).Status);
    }

    [Fact]
    public void MuteAll_RecordsRequestAndSystemMessage()
    {
        using var ctx = new OndaTestContext();
        var (code, owner) = CreateJoinedRoom(ctx);
        var guest = NewGuest();
        ctx.Rooms.JoinRoom(code, guest, 1, "Visitante", null);

        Assert.True(ctx.Rooms.MuteAllParticipants(code, owner, out var error));
        Assert.Null(error);

        var snapshot = ctx.Rooms.GetSnapshot(code);
        Assert.NotNull(snapshot);
        Assert.NotNull(snapshot!.MuteAllRequestedAt);
        Assert.Contains(
            ctx.Rooms.GetChatMessages(code),
            m => m.IsSystem && m.Text.Contains("silenciou todos"));
    }

    [Fact]
    public void HandRaise_TogglesPerParticipant()
    {
        using var ctx = new OndaTestContext();
        var (code, _) = CreateJoinedRoom(ctx);
        var guest = NewGuest();
        ctx.Rooms.JoinRoom(code, guest, 1, "Visitante", null);

        Assert.True(ctx.Rooms.ToggleHand(code, guest));
        var participant = ctx.Rooms.GetSnapshot(code)!.Participants.Single(p => p.Id == guest);
        Assert.True(participant.HandRaised);

        Assert.False(ctx.Rooms.ToggleHand(code, guest));
        participant = ctx.Rooms.GetSnapshot(code)!.Participants.Single(p => p.Id == guest);
        Assert.False(participant.HandRaised);

        Assert.Null(ctx.Rooms.ToggleHand(code, NewGuest()));
    }

    [Fact]
    public void Reactions_AreValidatedAndRateLimited()
    {
        using var ctx = new OndaTestContext();
        var (code, _) = CreateJoinedRoom(ctx);
        var guest = NewGuest();
        ctx.Rooms.JoinRoom(code, guest, 1, "Visitante", null);

        var received = new List<RoomReactionView>();
        ctx.Rooms.ReactionReceived += received.Add;

        Assert.True(ctx.Rooms.SendReaction(code, guest, "👍", out _));
        Assert.Single(received);

        // Cooldown de 400 ms: aceita sem publicar de novo.
        Assert.True(ctx.Rooms.SendReaction(code, guest, "❤️", out _));
        Assert.Single(received);

        ctx.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(ctx.Rooms.SendReaction(code, guest, "❤️", out _));
        Assert.Equal(2, received.Count);

        Assert.False(ctx.Rooms.SendReaction(code, guest, "bomba", out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void ConnectionQuality_IsNormalized()
    {
        using var ctx = new OndaTestContext();
        var (code, _) = CreateJoinedRoom(ctx);
        var guest = NewGuest();
        ctx.Rooms.JoinRoom(code, guest, 1, "Visitante", null);

        ctx.Rooms.SetConnectionQuality(code, guest, "poor");
        Assert.Equal(
            ConnectionQualityLevels.Poor,
            ctx.Rooms.GetSnapshot(code)!.Participants.Single(p => p.Id == guest).ConnectionQuality);

        ctx.Rooms.SetConnectionQuality(code, guest, "inventado");
        Assert.Equal(
            ConnectionQualityLevels.Unknown,
            ctx.Rooms.GetSnapshot(code)!.Participants.Single(p => p.Id == guest).ConnectionQuality);
    }

    [Fact]
    public void GuestIdentities_RespectTtl()
    {
        using var ctx = new OndaTestContext();
        var now = ctx.Clock.GetUtcNow();
        ctx.Store.UpsertGuestIdentity("hash-antigo", "guest-old", "Antigo", 0, now.AddDays(-100));
        ctx.Store.UpsertGuestIdentity("hash-novo", "guest-new", "Novo", 1, now);

        var removed = ctx.Store.DeleteGuestIdentitiesOlderThan(now.AddDays(-90));

        Assert.Equal(1, removed);
        Assert.Null(ctx.Store.GetGuestIdentity("hash-antigo"));
        Assert.NotNull(ctx.Store.GetGuestIdentity("hash-novo"));
    }
}

public sealed class RoomAttachmentTests
{
    private static string NewGuest() => Guid.NewGuid().ToString("N");

    private static async Task<(string Code, string Owner)> CreateJoinedRoomAsync(OndaTestContext ctx)
    {
        var owner = NewGuest();
        var created = ctx.Rooms.CreateRoom("Sala arquivos", null, owner, "Dono");
        Assert.True(created.Success);
        Assert.Equal(
            JoinRoomStatus.Success,
            ctx.Rooms.JoinRoom(created.RoomCode, owner, 0, "Dono", null).Status);
        return (created.RoomCode!, owner);
    }

    private static async Task<SaveAttachmentResult> UploadAsync(
        OndaTestContext ctx,
        string code,
        string guestId,
        string fileName,
        string contentType,
        byte[] payload)
    {
        using var stream = new MemoryStream(payload);
        return await ctx.Rooms.SaveAttachmentAsync(
            code,
            guestId,
            fileName,
            contentType,
            payload.Length,
            stream,
            CancellationToken.None);
    }

    [Fact]
    public async Task Upload_AppearsInChatAndCanBeDownloaded()
    {
        using var ctx = new OndaTestContext();
        var (code, owner) = await CreateJoinedRoomAsync(ctx);
        var payload = Encoding.UTF8.GetBytes("conteúdo do anexo");

        var result = await UploadAsync(ctx, code, owner, "nota.txt", "text/plain", payload);

        Assert.True(result.Success, result.Error);
        Assert.NotNull(result.Attachment);
        Assert.False(result.Attachment!.IsImage);

        var message = ctx.Rooms.GetChatMessages(code).Single(m => m.Attachment is not null);
        Assert.Equal("nota.txt", message.Attachment!.FileName);
        Assert.Equal(payload.Length, message.Attachment.SizeBytes);

        var download = ctx.Rooms.GetAttachmentDownload(code, owner, result.Attachment.Id);
        Assert.NotNull(download);
        Assert.True(File.Exists(download!.FilePath));
        Assert.Equal(payload, await File.ReadAllBytesAsync(download.FilePath));
    }

    [Fact]
    public async Task Upload_IsOnlyDownloadableByParticipants()
    {
        using var ctx = new OndaTestContext();
        var (code, owner) = await CreateJoinedRoomAsync(ctx);
        var result = await UploadAsync(
            ctx, code, owner, "foto.png", "image/png", Encoding.UTF8.GetBytes("png"));

        Assert.True(result.Success, result.Error);
        Assert.Null(ctx.Rooms.GetAttachmentDownload(code, NewGuest(), result.Attachment!.Id));
    }

    [Fact]
    public async Task Upload_RejectsFilesAboveTheLimit()
    {
        using var ctx = new OndaTestContext(
            configureStorage: options => options.Attachments.MaxFileBytes = 8);
        var (code, owner) = await CreateJoinedRoomAsync(ctx);

        var result = await UploadAsync(
            ctx, code, owner, "grande.bin", "application/octet-stream", new byte[20]);

        Assert.False(result.Success);
        Assert.Contains("limite", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            ctx.Rooms.GetChatMessages(code),
            m => m.Attachment is not null);
    }

    [Fact]
    public async Task Upload_RejectsWhenTheRoomQuotaIsFull()
    {
        using var ctx = new OndaTestContext(
            configureStorage: options => options.Attachments.MaxRoomBytes = 12);
        var (code, owner) = await CreateJoinedRoomAsync(ctx);

        var first = await UploadAsync(
            ctx, code, owner, "a.bin", "application/octet-stream", new byte[8]);
        Assert.True(first.Success, first.Error);

        var second = await UploadAsync(
            ctx, code, owner, "b.bin", "application/octet-stream", new byte[8]);
        Assert.False(second.Success);
        Assert.Contains("limite", second.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Upload_RejectsWhenTheServiceStorageIsFull()
    {
        using var ctx = new OndaTestContext(
            configureStorage: options => options.Attachments.MaxTotalBytes = 12);
        var (firstCode, firstOwner) = await CreateJoinedRoomAsync(ctx);

        var first = await UploadAsync(
            ctx, firstCode, firstOwner, "a.bin", "application/octet-stream", new byte[8]);
        Assert.True(first.Success, first.Error);

        var secondOwner = NewGuest();
        var secondRoom = ctx.Rooms.CreateRoom("Sala dois", null, secondOwner, "Dona");
        ctx.Rooms.JoinRoom(secondRoom.RoomCode, secondOwner, 0, "Dona", null);

        var second = await UploadAsync(
            ctx, secondRoom.RoomCode!, secondOwner, "b.bin", "application/octet-stream", new byte[8]);
        Assert.False(second.Success);
        Assert.Contains("cheio", second.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Upload_IsRejectedForBlockedChat()
    {
        using var ctx = new OndaTestContext();
        var (code, owner) = await CreateJoinedRoomAsync(ctx);
        var guest = NewGuest();
        ctx.Rooms.JoinRoom(code, guest, 1, "Visitante", null);
        Assert.True(ctx.Rooms.SetBlock(code, owner, guest, "chat", true, out _));

        var result = await UploadAsync(
            ctx, code, guest, "bloqueado.txt", "text/plain", Encoding.UTF8.GetBytes("x"));

        Assert.False(result.Success);
        Assert.Contains("bloqueou", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Upload_IsDeletedWithTheRoom()
    {
        using var ctx = new OndaTestContext();
        var (code, owner) = await CreateJoinedRoomAsync(ctx);
        var result = await UploadAsync(
            ctx, code, owner, "vida.txt", "text/plain", Encoding.UTF8.GetBytes("curta"));
        Assert.True(result.Success, result.Error);

        var download = ctx.Rooms.GetAttachmentDownload(code, owner, result.Attachment!.Id);
        Assert.NotNull(download);
        var path = download!.FilePath;

        ctx.Rooms.LeaveRoom(code, owner);
        ctx.Clock.Advance(TimeSpan.FromMinutes(31));
        ctx.Rooms.PurgeStale();

        Assert.False(File.Exists(path));
        Assert.Null(ctx.Rooms.GetAttachmentDownload(code, owner, result.Attachment.Id));
    }

    [Fact]
    public async Task TrimmingOldMessages_DeletesTheirAttachmentFiles()
    {
        using var ctx = new OndaTestContext();
        var owner = NewGuest();
        var created = ctx.Rooms.CreateRoom("Sala trim", null, owner, "Dono");
        var code = created.RoomCode!;

        async Task<(string AttachmentId, string Path)> AddAsync(string name)
        {
            var bytes = Encoding.UTF8.GetBytes(name);
            using var stream = new MemoryStream(bytes);
            var pending = await ctx.Store.WriteAttachmentAsync(
                code, name, "text/plain", bytes.Length, stream, CancellationToken.None);
            var view = new ChatAttachmentView(
                pending.Id,
                pending.FileName,
                pending.SizeBytes,
                pending.ContentType,
                false);
            ctx.Store.AppendMessage(
                code, owner, "Dono", pending.FileName, ctx.Clock.GetUtcNow(), false, 1, view);
            return (pending.Id, ctx.Store.GetAttachmentPath(code, pending.Id));
        }

        var first = await AddAsync("primeiro.txt");
        Assert.True(File.Exists(first.Path));

        var second = await AddAsync("segundo.txt");
        Assert.True(File.Exists(second.Path));

        Assert.False(File.Exists(first.Path));
        Assert.Null(ctx.Store.GetAttachment(code, first.AttachmentId));
        Assert.NotNull(ctx.Store.GetAttachment(code, second.AttachmentId));
    }

    [Fact]
    public async Task Upload_CanBeGivenToASecondParticipant()
    {
        using var ctx = new OndaTestContext();
        var (code, owner) = await CreateJoinedRoomAsync(ctx);
        var guest = NewGuest();
        ctx.Rooms.JoinRoom(code, guest, 1, "Visitante", null);

        var result = await UploadAsync(
            ctx, code, owner, "compartilhado.txt", "text/plain", Encoding.UTF8.GetBytes("oi"));
        Assert.True(result.Success, result.Error);

        var download = ctx.Rooms.GetAttachmentDownload(code, guest, result.Attachment!.Id);
        Assert.NotNull(download);
        Assert.True(File.Exists(download!.FilePath));
    }
}
