using System.Security.Cryptography;

namespace Onda.Services;

public sealed record HandoffTicket(
    string RoomId,
    string GuestId,
    string Name,
    int AvatarTone);

/// <summary>
/// Tokens de uso único que transferem a sessão de um convidado para o app
/// desktop. Não conhece o estado das salas: recebe o id da sala e devolve os
/// dados capturados no momento da criação.
/// </summary>
public sealed class RoomHandoffService
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private const int MaxTokens = 500;

    private readonly object _sync = new();
    private readonly Dictionary<string, TicketState> _tickets = new(StringComparer.Ordinal);
    private readonly TimeProvider _time;

    public RoomHandoffService(TimeProvider time)
    {
        _time = time;
    }

    public bool TryCreate(
        string roomId,
        string guestId,
        string name,
        int avatarTone,
        out string? token,
        out string? error)
    {
        var now = _time.GetUtcNow();
        lock (_sync)
        {
            PruneLocked(now);

            if (_tickets.Count >= MaxTokens)
            {
                token = null;
                error = "Muitas transferências em andamento. Tente novamente.";
                return false;
            }

            token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            _tickets[token] = new TicketState
            {
                RoomId = roomId,
                GuestId = guestId,
                Name = name,
                AvatarTone = avatarTone,
                ExpiresAt = now + Lifetime
            };
            error = null;
            return true;
        }
    }

    public bool TryRedeem(
        string? rawToken,
        string roomId,
        out HandoffTicket? ticket,
        out string? error)
    {
        ticket = null;
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            error = "Token de transferência inválido.";
            return false;
        }

        var now = _time.GetUtcNow();
        lock (_sync)
        {
            PruneLocked(now);

            if (!_tickets.TryGetValue(rawToken, out var state))
            {
                error = "Este link de transferência expirou ou já foi usado.";
                return false;
            }

            if (state.ExpiresAt <= now)
            {
                _tickets.Remove(rawToken);
                error = "Este link de transferência expirou.";
                return false;
            }

            if (!string.Equals(state.RoomId, roomId, StringComparison.OrdinalIgnoreCase))
            {
                _tickets.Remove(rawToken);
                error = "A sala da transferência não existe mais.";
                return false;
            }

            _tickets.Remove(rawToken);
            ticket = new HandoffTicket(state.RoomId, state.GuestId, state.Name, state.AvatarTone);
            error = null;
            return true;
        }
    }

    private void PruneLocked(DateTimeOffset now)
    {
        foreach (var expired in _tickets
            .Where(pair => pair.Value.ExpiresAt <= now)
            .Select(pair => pair.Key)
            .ToArray())
        {
            _tickets.Remove(expired);
        }
    }

    private sealed class TicketState
    {
        public required string RoomId { get; init; }
        public required string GuestId { get; init; }
        public required string Name { get; init; }
        public int AvatarTone { get; init; }
        public DateTimeOffset ExpiresAt { get; init; }
    }
}
