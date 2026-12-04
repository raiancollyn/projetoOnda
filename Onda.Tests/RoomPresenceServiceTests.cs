using Onda.Services;
using Xunit;

namespace Onda.Tests;

public sealed class RoomPresenceServiceTests
{
    private static readonly DateTimeOffset Start =
        new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static (RoomPresenceService Service, FakeTimeProvider Clock, RoomState Room, ParticipantState Participant) Create()
    {
        var clock = new FakeTimeProvider(Start);
        var service = new RoomPresenceService(clock);
        var room = new RoomState
        {
            Id = "sala1",
            Name = "Sala",
            OwnerId = "dono",
            OwnerName = "Dono",
            CreatedAt = Start,
            LastActivityAt = Start,
            MaxParticipants = 8
        };
        var participant = new ParticipantState
        {
            Id = "g1",
            Name = "Convidado",
            AvatarTone = 1,
            JoinedAt = Start,
            LastSeen = Start,
            LastClientSeen = Start,
            PresenceToken = "token-atual"
        };
        room.Participants[participant.Id] = participant;
        return (service, clock, room, participant);
    }

    [Fact]
    public void UpdateMediaState_RespectsBlocksAndPunishment()
    {
        var (service, _, room, participant) = Create();
        participant.MicBlocked = true;

        Assert.True(service.UpdateMediaState(room, "g1", true, true, true, true, Start));
        Assert.False(participant.MicOn);
        Assert.True(participant.CameraOn);
        Assert.True(participant.ScreenOn);
        Assert.True(participant.ScreenWithAudio);

        participant.PunishedUntil = Start.AddMinutes(10);
        service.UpdateMediaState(room, "g1", true, true, true, true, Start);
        Assert.False(participant.MicOn);
        Assert.False(participant.CameraOn);
        Assert.False(participant.ScreenOn);
        Assert.False(participant.ScreenWithAudio);
        Assert.False(participant.Speaking);
    }

    [Fact]
    public void TouchFromClient_AdvancesBothPresenceClocks()
    {
        var (service, clock, room, participant) = Create();
        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.True(service.TouchFromClient(room, "g1", clock.GetUtcNow()));

        Assert.Equal(clock.GetUtcNow(), participant.LastSeen);
        Assert.Equal(clock.GetUtcNow(), participant.LastClientSeen);
    }

    [Fact]
    public void GetStaleParticipants_RespectsTheNativeMediaLease()
    {
        var (service, _, room, participant) = Create();
        participant.LastSeen = Start.AddMinutes(-3);
        participant.LastClientSeen = Start.AddMinutes(-1);

        Assert.Single(service.GetStaleParticipants(room, Start));

        participant.NativeMediaActiveUntil = Start.AddMinutes(10);
        Assert.Empty(service.GetStaleParticipants(room, Start));
    }

    [Fact]
    public void TouchNative_CreatesParticipantAndKeepsTheProvidedToken()
    {
        var (service, _, room, _) = Create();
        room.Participants.Clear();
        room.OwnerId = "novo";

        var result = service.TouchNative(room, "novo", "Nova Pessoa", 99, "token-recebido", Start);

        Assert.NotNull(result);
        Assert.True(result.Entered);
        Assert.True(room.Participants.ContainsKey("novo"));
        Assert.Equal("Nova Pessoa", room.OwnerName);
        Assert.Equal("token-recebido", room.Participants["novo"].PresenceToken);
        Assert.InRange(room.Participants["novo"].AvatarTone, 0, GuestSession.AvatarToneCount - 1);
    }

    [Fact]
    public void ClearExpiredPunishments_ReturnsAndClearsExpiredOnes()
    {
        var (service, _, room, participant) = Create();
        participant.PunishedUntil = Start.AddMinutes(-1);

        var expired = service.ClearExpiredPunishments(room, Start);

        Assert.Single(expired);
        Assert.Null(participant.PunishedUntil);
    }
}
