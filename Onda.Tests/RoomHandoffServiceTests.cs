using Onda.Services;
using Xunit;

namespace Onda.Tests;

public sealed class RoomHandoffServiceTests
{
    private static RoomHandoffService Create(DateTimeOffset now) =>
        new(new FakeTimeProvider(now));

    [Fact]
    public void CreateAndRedeem_ReturnsTheCapturedGuestOnce()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        var handoffs = new RoomHandoffService(clock);

        Assert.True(handoffs.TryCreate("sala1", "convidado1", "Ana", 3, out var token, out var createError));
        Assert.Null(createError);
        Assert.False(string.IsNullOrWhiteSpace(token));

        Assert.True(handoffs.TryRedeem(token, "sala1", out var ticket, out var redeemError));
        Assert.Null(redeemError);
        Assert.NotNull(ticket);
        Assert.Equal("convidado1", ticket.GuestId);
        Assert.Equal("Ana", ticket.Name);
        Assert.Equal(3, ticket.AvatarTone);

        Assert.False(handoffs.TryRedeem(token, "sala1", out _, out _));
    }

    [Fact]
    public void Token_ExpiresAfterItsLifetime()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        var handoffs = new RoomHandoffService(clock);
        Assert.True(handoffs.TryCreate("sala1", "convidado1", "Ana", 0, out var token, out _));

        clock.Advance(RoomHandoffService.Lifetime + TimeSpan.FromMinutes(1));

        Assert.False(handoffs.TryRedeem(token, "sala1", out _, out var error));
        Assert.Contains("expirou", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Token_IsRejectedForAnotherRoomAndConsumed()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        var handoffs = new RoomHandoffService(clock);
        Assert.True(handoffs.TryCreate("sala1", "convidado1", "Ana", 0, out var token, out _));

        Assert.False(handoffs.TryRedeem(token, "sala2", out _, out var error));
        Assert.Contains("sala", error, StringComparison.OrdinalIgnoreCase);

        Assert.False(handoffs.TryRedeem(token, "sala1", out _, out _));
    }
}
