using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Onda.Models;

namespace Onda.Services;

/// <summary>
/// Hash, verificação, memória de senha por convidado e bloqueio progressivo.
/// Não conhece o estado das salas: recebe apenas os dados de senha e o id da
/// sala, então pode ser testado e evoluído separadamente do RoomService.
/// </summary>
public sealed class RoomPasswordService
{
    public const int AttemptThreshold = 5;
    public static readonly TimeSpan AttemptWindow = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan LockoutBase = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan LockoutMax = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan RoomAccessLifetime = TimeSpan.FromDays(30);

    private static readonly TimeSpan RoomAccessPruneInterval = TimeSpan.FromHours(6);
    private const int HashIterations = 120_000;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    private readonly object _sync = new();
    private readonly SemaphoreSlim _slots = new(4, 4);
    private readonly Dictionary<string, PasswordAttemptState> _attempts =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ChatStore _chatStore;
    private readonly TimeProvider _time;
    private readonly ILogger<RoomPasswordService> _logger;
    private DateTimeOffset _lastAccessPrune;

    public RoomPasswordService(
        ChatStore chatStore,
        TimeProvider time,
        ILogger<RoomPasswordService> logger)
    {
        _chatStore = chatStore;
        _time = time;
        _logger = logger;
    }

    public string CreateSalt() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(SaltBytes));

    public string HashPassword(string password, string salt)
    {
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            password,
            Convert.FromBase64String(salt),
            HashIterations,
            HashAlgorithmName.SHA256,
            HashBytes);
        return Convert.ToBase64String(hash);
    }

    public string Fingerprint(string? passwordHash)
    {
        if (passwordHash is null)
        {
            return string.Empty;
        }

        var bytes = System.Text.Encoding.UTF8.GetBytes(passwordHash);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    public bool Verify(string password, string? salt, string? hash)
    {
        if (salt is null || hash is null)
        {
            return true;
        }

        var computed = HashPassword(password.Trim(), salt);
        if (computed.Length != hash.Length)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.ASCII.GetBytes(computed),
            System.Text.Encoding.ASCII.GetBytes(hash));
    }

    /// <summary>
    /// Calcula o PBKDF2 fora do lock do RoomService, com no máximo quatro
    /// hashes simultâneos para não virar amplificador de CPU.
    /// </summary>
    public PasswordSnapshot? Prepare(string? password, string? salt, string? hash)
    {
        if (string.IsNullOrWhiteSpace(password) || salt is null || hash is null)
        {
            return null;
        }

        _slots.Wait();
        try
        {
            return new PasswordSnapshot(salt, hash, Verify(password, salt, hash));
        }
        finally
        {
            _slots.Release();
        }
    }

    public bool Check(
        string password,
        string? salt,
        string? hash,
        PasswordSnapshot? snapshot)
    {
        if (snapshot is not null &&
            salt is not null &&
            hash is not null &&
            string.Equals(snapshot.Salt, salt, StringComparison.Ordinal) &&
            string.Equals(snapshot.Hash, hash, StringComparison.Ordinal))
        {
            return snapshot.Verified;
        }

        return Verify(password, salt, hash);
    }

    public bool HasAccess(string roomId, string? passwordHash, string guestId)
    {
        if (passwordHash is null || string.IsNullOrWhiteSpace(guestId))
        {
            return false;
        }

        try
        {
            return _chatStore.HasRoomAccess(roomId, guestId, Fingerprint(passwordHash));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not read the stored room access for {RoomCode}.", roomId);
            return false;
        }
    }

    public void GrantAccess(
        string roomId,
        string? passwordHash,
        string guestId,
        DateTimeOffset now)
    {
        if (passwordHash is null || string.IsNullOrWhiteSpace(guestId))
        {
            return;
        }

        try
        {
            _chatStore.GrantRoomAccess(roomId, guestId, Fingerprint(passwordHash), now);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not store the room access for {RoomCode}.", roomId);
        }
    }

    public void RevokeAccess(string roomId, string guestId)
    {
        try
        {
            _chatStore.RevokeRoomAccess(roomId, guestId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not revoke the room access for {RoomCode}.", roomId);
        }
    }

    public void PruneAccess(DateTimeOffset now)
    {
        lock (_sync)
        {
            if (now - _lastAccessPrune < RoomAccessPruneInterval)
            {
                return;
            }

            _lastAccessPrune = now;
        }

        try
        {
            var removed = _chatStore.DeleteRoomAccessOlderThan(now - RoomAccessLifetime);
            if (removed > 0)
            {
                _logger.LogInformation("Removed {Count} expired room access grants.", removed);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not prune the expired room access grants.");
        }
    }

    public bool TryGetLockout(string code, DateTimeOffset now, out TimeSpan retryAfter)
    {
        lock (_sync)
        {
            retryAfter = TimeSpan.Zero;
            if (!_attempts.TryGetValue(code, out var state) || state.LockedUntil is null)
            {
                return false;
            }

            if (state.LockedUntil <= now)
            {
                state.LockedUntil = null;
                state.Failures = 0;
                return false;
            }

            retryAfter = state.LockedUntil.Value - now;
            return true;
        }
    }

    public void RegisterFailure(string code, DateTimeOffset now)
    {
        lock (_sync)
        {
            if (!_attempts.TryGetValue(code, out var state))
            {
                state = new PasswordAttemptState();
                _attempts[code] = state;
            }

            if (now - state.LastFailureAt > AttemptWindow)
            {
                state.Failures = 0;
            }

            state.Failures++;
            state.LastFailureAt = now;

            if (state.Failures >= AttemptThreshold)
            {
                var exponent = Math.Min(state.Failures - AttemptThreshold, 5);
                var delay = TimeSpan.FromSeconds(
                    LockoutBase.TotalSeconds * Math.Pow(2, exponent));
                if (delay > LockoutMax)
                {
                    delay = LockoutMax;
                }

                state.LockedUntil = now + delay;
            }
        }
    }

    public void ResetFailures(string code)
    {
        lock (_sync)
        {
            _attempts.Remove(code);
        }
    }

    public void PruneFailures(DateTimeOffset now)
    {
        lock (_sync)
        {
            var cutoff = now - AttemptWindow;
            foreach (var staleCode in _attempts
                .Where(pair =>
                    pair.Value.LastFailureAt < cutoff &&
                    (pair.Value.LockedUntil is null || pair.Value.LockedUntil <= now))
                .Select(pair => pair.Key)
                .ToArray())
            {
                _attempts.Remove(staleCode);
            }
        }
    }

    private sealed class PasswordAttemptState
    {
        public int Failures { get; set; }
        public DateTimeOffset LastFailureAt { get; set; }
        public DateTimeOffset? LockedUntil { get; set; }
    }
}

public sealed record PasswordSnapshot(string Salt, string Hash, bool Verified);
