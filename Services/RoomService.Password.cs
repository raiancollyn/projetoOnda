using Onda.Models;

namespace Onda.Services;

public sealed partial class RoomService
{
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

        _passwords.RevokeAccess(code, guestId);
    }

    private bool HasStoredRoomAccess(RoomState room, string guestId) =>
        _passwords.HasAccess(room.Id, room.PasswordHash, guestId);

    private void StoreRoomAccess(RoomState room, string guestId, DateTimeOffset now) =>
        _passwords.GrantAccess(room.Id, room.PasswordHash, guestId, now);

    private void TryRevokeRoomAccess(string roomId, string guestId) =>
        _passwords.RevokeAccess(roomId, guestId);

    private void PruneRoomAccessLocked(DateTimeOffset now) =>
        _passwords.PruneAccess(now);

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

        return _passwords.Prepare(password, salt, hash);
    }

    private bool CheckPassword(RoomState room, string password, PasswordSnapshot? snapshot) =>
        _passwords.Check(password, room.PasswordSalt, room.PasswordHash, snapshot);

    private bool IsPasswordLockedLocked(
        string code,
        DateTimeOffset now,
        out TimeSpan retryAfter) =>
        _passwords.TryGetLockout(code, now, out retryAfter);

    private void RegisterPasswordFailureLocked(string code, DateTimeOffset now) =>
        _passwords.RegisterFailure(code, now);

    private void ResetPasswordFailuresLocked(string code) =>
        _passwords.ResetFailures(code);
}
