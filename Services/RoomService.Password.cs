using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Onda.Models;

namespace Onda.Services;

public sealed partial class RoomService
{
    private static string HashPassword(string password, string salt)
    {
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            password,
            Convert.FromBase64String(salt),
            PasswordHashIterations,
            HashAlgorithmName.SHA256,
            PasswordHashBytes);
        return Convert.ToBase64String(hash);
    }


    /// <summary>
    /// Identifica a senha atual da sala. Se o dono trocar a senha, as
    /// autorizações antigas deixam de valer automaticamente.
    /// </summary>
    private static string PasswordFingerprint(RoomState room)
    {
        if (room.PasswordHash is null)
        {
            return string.Empty;
        }

        var bytes = System.Text.Encoding.UTF8.GetBytes(room.PasswordHash);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }


    private bool HasStoredRoomAccess(RoomState room, string guestId)
    {
        if (room.PasswordHash is null || string.IsNullOrWhiteSpace(guestId))
        {
            return false;
        }

        try
        {
            return _chatStore.HasRoomAccess(room.Id, guestId, PasswordFingerprint(room));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not read the stored room access for {RoomCode}.", room.Id);
            return false;
        }
    }


    private void StoreRoomAccess(RoomState room, string guestId, DateTimeOffset now)
    {
        if (room.PasswordHash is null || string.IsNullOrWhiteSpace(guestId))
        {
            return;
        }

        try
        {
            _chatStore.GrantRoomAccess(room.Id, guestId, PasswordFingerprint(room), now);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not store the room access for {RoomCode}.", room.Id);
        }
    }


    /// <summary>
    /// Esquece a senha já validada por este convidado. Usado quando ele sai da
    /// sala por vontade própria, é expulso ou banido.
    /// </summary>
    public void RevokeRoomAccess(string? rawCode, string guestId)
    {
        var code = InputRules.NormalizeRoomCode(rawCode);
        if (code is null || string.IsNullOrWhiteSpace(guestId))
        {
            return;
        }

        TryRevokeRoomAccess(code, guestId);
    }


    private void TryRevokeRoomAccess(string roomId, string guestId)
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


    /// <summary>
    /// Remove autorizações de senha antigas, para a tabela não crescer sem
    /// limite em salas que ficam ativas por muito tempo.
    /// </summary>
    private void PruneRoomAccessLocked(DateTimeOffset now)
    {
        if (now - _lastRoomAccessPrune < RoomAccessPruneInterval)
        {
            return;
        }

        _lastRoomAccessPrune = now;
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


    private static bool VerifyPassword(string password, RoomState room)
    {
        if (room.PasswordSalt is null || room.PasswordHash is null)
        {
            return true;
        }

        return VerifyPassword(password, room.PasswordSalt, room.PasswordHash);
    }


    private static bool VerifyPassword(string password, string salt, string hash)
    {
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
    /// Lê a senha da sala sob lock e roda o PBKDF2 fora dele. Devolve null
    /// quando não há senha para conferir (sala aberta, dono ou senha vazia).
    /// </summary>
    private PasswordSnapshot? SnapshotPassword(string code, string guestId, string? password)
    {
        if (string.IsNullOrWhiteSpace(password))
        {
            return null;
        }

        string? salt = null;
        string? hash = null;
        lock (_sync)
        {
            var room = EnsureRoomLocked(code);
            if (room is not null &&
                room.HasPassword &&
                !string.Equals(room.OwnerId, guestId, StringComparison.Ordinal) &&
                room.PasswordSalt is not null &&
                room.PasswordHash is not null)
            {
                salt = room.PasswordSalt;
                hash = room.PasswordHash;
            }
        }

        if (salt is null || hash is null)
        {
            return null;
        }

        return new PasswordSnapshot(salt, hash, VerifyPasswordOffLock(password, salt, hash));
    }


    private bool CheckPassword(RoomState room, string password, PasswordSnapshot? snapshot)
    {
        if (snapshot is not null &&
            room.PasswordSalt is not null &&
            room.PasswordHash is not null &&
            string.Equals(snapshot.Salt, room.PasswordSalt, StringComparison.Ordinal) &&
            string.Equals(snapshot.Hash, room.PasswordHash, StringComparison.Ordinal))
        {
            return snapshot.Verified;
        }

        // Sem snapshot, ou a senha mudou entre as duas fases: confere aqui.
        return VerifyPassword(password, room);
    }


    private bool VerifyPasswordOffLock(string password, string salt, string hash)
    {
        // No máximo 4 hashes simultâneos: paralelismo sem virar amplificador
        // de CPU (o lock global antes serializava o serviço inteiro).
        _passwordSlots.Wait();
        try
        {
            return VerifyPassword(password, salt, hash);
        }
        finally
        {
            _passwordSlots.Release();
        }
    }


    private bool IsPasswordLockedLocked(string code, DateTimeOffset now, out TimeSpan retryAfter)
    {
        retryAfter = TimeSpan.Zero;
        if (!_passwordAttempts.TryGetValue(code, out var state) || state.LockedUntil is null)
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


    private void RegisterPasswordFailureLocked(string code, DateTimeOffset now)
    {
        if (!_passwordAttempts.TryGetValue(code, out var state))
        {
            state = new PasswordAttemptState();
            _passwordAttempts[code] = state;
        }

        if (now - state.LastFailureAt > PasswordAttemptWindow)
        {
            state.Failures = 0;
        }

        state.Failures++;
        state.LastFailureAt = now;

        if (state.Failures >= PasswordAttemptThreshold)
        {
            var exponent = Math.Min(state.Failures - PasswordAttemptThreshold, 5);
            var delay = TimeSpan.FromSeconds(
                PasswordLockoutBase.TotalSeconds * Math.Pow(2, exponent));
            if (delay > PasswordLockoutMax)
            {
                delay = PasswordLockoutMax;
            }

            state.LockedUntil = now + delay;
        }
    }


    private void ResetPasswordFailuresLocked(string code) => _passwordAttempts.Remove(code);

}
