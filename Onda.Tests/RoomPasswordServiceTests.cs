using Microsoft.Extensions.Logging.Abstractions;
using Onda.Services;
using Xunit;

namespace Onda.Tests;

public sealed class RoomPasswordServiceTests
{
    private static RoomPasswordService Create(OndaTestContext context) =>
        new(context.Store, context.Clock, NullLogger<RoomPasswordService>.Instance);

    [Fact]
    public void HashAndVerify_AcceptsTheRightPassword()
    {
        using var context = new OndaTestContext();
        var passwords = Create(context);
        var salt = passwords.CreateSalt();
        var hash = passwords.HashPassword("senha-correta", salt);

        Assert.True(passwords.Verify("senha-correta", salt, hash));
        Assert.False(passwords.Verify("senha-errada", salt, hash));
        Assert.True(passwords.Verify("qualquer", null, null));
    }

    [Fact]
    public void PrepareAndCheck_ReusesTheSnapshotUntilTheHashChanges()
    {
        using var context = new OndaTestContext();
        var passwords = Create(context);
        var salt = passwords.CreateSalt();
        var hash = passwords.HashPassword("segredo", salt);

        var snapshot = passwords.Prepare("segredo", salt, hash);
        Assert.NotNull(snapshot);
        Assert.True(passwords.Check("segredo", salt, hash, snapshot));

        var otherHash = passwords.HashPassword("outra-senha", salt);
        Assert.False(passwords.Check("segredo", salt, otherHash, snapshot));
        Assert.True(passwords.Check("outra-senha", salt, otherHash, snapshot));
    }

    [Fact]
    public void Lockout_StartsAfterFiveFailuresAndResets()
    {
        using var context = new OndaTestContext();
        var passwords = Create(context);
        var now = context.Clock.GetUtcNow();

        for (var attempt = 0; attempt < 4; attempt++)
        {
            passwords.RegisterFailure("abc123", now);
        }

        Assert.False(passwords.TryGetLockout("abc123", now, out _));

        passwords.RegisterFailure("abc123", now);
        Assert.True(passwords.TryGetLockout("abc123", now, out var retryAfter));
        Assert.True(retryAfter > TimeSpan.Zero);

        passwords.ResetFailures("abc123");
        Assert.False(passwords.TryGetLockout("abc123", now, out _));
    }

    [Fact]
    public void AccessGrant_IsTiedToTheCurrentPasswordFingerprint()
    {
        using var context = new OndaTestContext();
        var passwords = Create(context);
        var now = context.Clock.GetUtcNow();
        var created = context.Rooms.CreateRoom("Sala de senha", null, "dono1", "Dono");
        Assert.True(created.Success);
        var roomId = created.RoomCode!;
        const string guestId = "convidado1";
        const string currentHash = "hash-atual";

        Assert.False(passwords.HasAccess(roomId, currentHash, guestId));

        passwords.GrantAccess(roomId, currentHash, guestId, now);
        Assert.True(passwords.HasAccess(roomId, currentHash, guestId));
        Assert.False(passwords.HasAccess(roomId, "hash-antigo", guestId));

        passwords.RevokeAccess(roomId, guestId);
        Assert.False(passwords.HasAccess(roomId, currentHash, guestId));
    }

    [Fact]
    public void PruneAccess_RemovesGrantsOlderThanThirtyDays()
    {
        using var context = new OndaTestContext();
        var passwords = Create(context);
        var now = context.Clock.GetUtcNow();
        var created = context.Rooms.CreateRoom("Sala de prune", null, "dono2", "Dono");
        Assert.True(created.Success);
        var roomId = created.RoomCode!;

        passwords.GrantAccess(roomId, "hash", "antigo", now.AddDays(-31));
        passwords.GrantAccess(roomId, "hash", "recente", now);

        passwords.PruneAccess(now);

        Assert.False(passwords.HasAccess(roomId, "hash", "antigo"));
        Assert.True(passwords.HasAccess(roomId, "hash", "recente"));
    }
}
