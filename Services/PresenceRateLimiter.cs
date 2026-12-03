using Microsoft.Extensions.Caching.Memory;
using Onda.Models;

namespace Onda.Services;

/// <summary>
/// Fixed-window limit per (room, guest). It runs after presence authentication,
/// so only real participants create buckets; a shared IP (NAT, school, office)
/// does not make different people compete for the same quota.
/// </summary>
public sealed class PresenceRateLimiter
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan EntryLifetime = TimeSpan.FromMinutes(3);

    private readonly IMemoryCache _cache;
    private readonly TimeProvider _time;
    private readonly int _permitLimit;

    public PresenceRateLimiter(
        IMemoryCache cache,
        TimeProvider time,
        IConfiguration configuration)
    {
        _cache = cache;
        _time = time;
        _permitLimit = Math.Max(
            1,
            configuration.GetValue("Security:PresenceParticipantPerMinute", 600));
    }

    public bool TryAcquire(string roomId, string guestId)
    {
        var code = InputRules.NormalizeRoomCode(roomId);
        if (code is null || string.IsNullOrWhiteSpace(guestId))
        {
            return false;
        }

        // A sala entra normalizada para que variantes de maiúsculas do código
        // não criem baldes diferentes para o mesmo participante.
        var key = $"onda-presence-limit:{code}:{guestId}";
        var now = _time.GetUtcNow();

        var counter = _cache.GetOrCreate(key, entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = EntryLifetime;
            return new Counter { StartedAt = now };
        });

        if (counter is null)
        {
            return false;
        }

        lock (counter)
        {
            if (now - counter.StartedAt >= Window)
            {
                counter.StartedAt = now;
                counter.Count = 0;
            }

            if (counter.Count >= _permitLimit)
            {
                return false;
            }

            counter.Count++;
            return true;
        }
    }

    private sealed class Counter
    {
        public DateTimeOffset StartedAt { get; set; }
        public int Count { get; set; }
    }
}
