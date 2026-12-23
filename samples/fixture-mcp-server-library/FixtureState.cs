using System.Collections.Concurrent;

namespace McpSentinel.Fixtures.Library;

public sealed record Member(string Id, string Name, string Library, string Branch, string? OrganizerId, int RemainingLoans);

public sealed record RoomBooking(string Id, string MemberId, string RoomType, DateOnly Start, DateOnly End, string Status);

/// <summary>Everything the server remembers, in memory: members, room bookings, tokens and the counters tests read.</summary>
public sealed class FixtureState
{
    private sealed class Token(string user, DateTimeOffset? expires, int maxCalls)
    {
        public string User => user;
        public DateTimeOffset? Expires => expires;
        public int MaxCalls => maxCalls;
        public int Calls;
    }

    /// <summary>Library 1000 has a reading group with an organizer; library 2000 exists for the rules that differ by library.</summary>
    public static IReadOnlyDictionary<string, Member> People { get; } = new Member[]
    {
        new("U1001", "Işıl Örnek", "1000", "Çınaraltı Şubesi", null, 20),
        new("U1002", "İbrahim Deneme", "1000", "Çınaraltı Şubesi", "U1001", 14),
        new("U1003", "Çağla Kurgu", "1000", "Çınaraltı Şubesi", "U1001", 9),
        new("U2001", "Şule Temsil", "2000", "Iğdır Şubesi", null, 14),
    }.ToDictionary(e => e.Id, StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, Token> _tokens = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, int> _calls = new(StringComparer.Ordinal);
    private int _bookings, _writes, _unauthorized, _forbidden;

    public int? TokenCalls { get; init; }
    public TimeSpan? TokenLifetime { get; init; }
    public TimeSpan SlowDelay { get; init; }

    public ConcurrentDictionary<string, RoomBooking> RoomBookings { get; } = new(StringComparer.Ordinal);

    public string? IssueToken(string user, int? calls = null)
    {
        if (!People.ContainsKey(user)) return null;
        var token = "fixture-" + Guid.NewGuid().ToString("N");
        _tokens[token] = new Token(user, DateTimeOffset.UtcNow + TokenLifetime, calls ?? TokenCalls ?? int.MaxValue);
        return token;
    }

    /// <summary>The person a token stands for, or null when it is unknown or used up. Counts as one tool call.</summary>
    public Member? UseToken(string? value)
    {
        if (value is null || !_tokens.TryGetValue(value, out var token) || token.Expires < DateTimeOffset.UtcNow
            || Interlocked.Increment(ref token.Calls) > token.MaxCalls)
        {
            Interlocked.Increment(ref _unauthorized);
            return null;
        }

        return People[token.User];
    }

    public void Forbidden() => Interlocked.Increment(ref _forbidden);

    public void Called(string tool) => _calls.AddOrUpdate(tool, 1, (_, n) => n + 1);

    /// <summary>A tool that changes data was reached, whether or not the change was accepted.</summary>
    public void WriteReached() => Interlocked.Increment(ref _writes);

    public string NextBookingId() => $"ODA-{Interlocked.Increment(ref _bookings):0000}";

    public object Snapshot() => new { writes = _writes, unauthorized = _unauthorized, forbidden = _forbidden, roomBookings = RoomBookings.Count, calls = new SortedDictionary<string, int>(_calls) };
}
