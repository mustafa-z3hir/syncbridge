using System.Security.Cryptography;

namespace SyncBridge.Host;

public enum PairingTokenStatus
{
    Valid,
    Invalid,
    Expired,
    Used
}

public sealed record PairingTokenInfo(
    string Token,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    bool Used);

/// <summary>
/// Manages single-use, 10-minute TTL pairing tokens (32 random bytes, base64url without padding).
/// </summary>
public sealed class PairingService
{
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(10);

    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, PairingTokenEntry> _tokens = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    public PairingService(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public PairingTokenInfo CreateToken(TimeSpan? ttl = null)
    {
        var raw = RandomNumberGenerator.GetBytes(32);
        var token = Base64UrlEncode(raw);
        var now = _timeProvider.GetUtcNow();
        var expires = now + (ttl ?? DefaultTtl);

        lock (_lock)
        {
            CleanupExpiredLocked(now);
            _tokens[token] = new PairingTokenEntry(token, now, expires);
        }

        return new PairingTokenInfo(token, now, expires, false);
    }

    public PairingTokenStatus GetTokenStatus(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
            return PairingTokenStatus.Invalid;

        var now = _timeProvider.GetUtcNow();
        lock (_lock)
        {
            if (!_tokens.TryGetValue(token, out var entry))
                return PairingTokenStatus.Invalid;
            if (entry.Used)
                return PairingTokenStatus.Used;
            if (now >= entry.ExpiresAt)
                return PairingTokenStatus.Expired;
            return PairingTokenStatus.Valid;
        }
    }

    /// <summary>
    /// Validates and atomically marks the token as used before returning Valid.
    /// </summary>
    public PairingTokenStatus TryConsumeToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
            return PairingTokenStatus.Invalid;

        var now = _timeProvider.GetUtcNow();
        lock (_lock)
        {
            if (!_tokens.TryGetValue(token, out var entry))
                return PairingTokenStatus.Invalid;
            if (entry.Used)
                return PairingTokenStatus.Used;
            if (now >= entry.ExpiresAt)
                return PairingTokenStatus.Expired;

            entry.Used = true;
            return PairingTokenStatus.Valid;
        }
    }

    public IReadOnlyList<PairingTokenInfo> ListActiveTokens()
    {
        var now = _timeProvider.GetUtcNow();
        lock (_lock)
        {
            return _tokens.Values
                .Where(e => !e.Used && now < e.ExpiresAt)
                .Select(e => new PairingTokenInfo(e.Token, e.CreatedAt, e.ExpiresAt, e.Used))
                .ToList();
        }
    }

    public bool CancelToken(string token)
    {
        lock (_lock)
        {
            return _tokens.Remove(token);
        }
    }

    private void CleanupExpiredLocked(DateTimeOffset now)
    {
        // Keep recently expired/used tokens for 1 hour so HTTP landing page can return 410 Gone
        var cutoff = now.AddHours(-1);
        var toRemove = _tokens
            .Where(kv => kv.Value.ExpiresAt < cutoff)
            .Select(kv => kv.Key)
            .ToList();
        foreach (var k in toRemove)
            _tokens.Remove(k);
    }

    public static string Base64UrlEncode(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private sealed class PairingTokenEntry(string token, DateTimeOffset createdAt, DateTimeOffset expiresAt)
    {
        public string Token { get; } = token;
        public DateTimeOffset CreatedAt { get; } = createdAt;
        public DateTimeOffset ExpiresAt { get; } = expiresAt;
        public bool Used { get; set; }
    }
}
