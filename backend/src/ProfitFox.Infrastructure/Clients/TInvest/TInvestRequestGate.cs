using System.Security.Cryptography;
using System.Text;

using ProfitFox.Application.Exceptions;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Infrastructure.Clients.TInvest;

/// <summary>
///     The limiter of the requests to T-Invest (change take-moex-idea-trades, design.md, decision 15): a sliding window of a
///     minute per token and group of methods, with the budgets of <see cref="TInvestLimits" />, and a pause the broker asked
///     for after <c>RESOURCE_EXHAUSTED</c>. A call over its budget or within a pause does not wait inside the tick: it ends
///     with <see cref="ExchangePausedException" /> at once, naming the moment it may go again. The windows are kept under the
///     SHA-256 of the token, never under the token itself.
/// </summary>
internal sealed class TInvestRequestGate(TInvestLimits limits, TimeProvider time)
{
    /// <summary>
    ///     The window of the budget.
    /// </summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    /// <summary>
    ///     The pause when the broker names no moment of the reset.
    /// </summary>
    public static readonly TimeSpan DefaultPause = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan ShortestPause = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LongestPause = TimeSpan.FromSeconds(3600);

    private readonly Lock _lock = new Lock();
    private readonly Dictionary<(string Key, TInvestGroup Group), Slot> _slots = new Dictionary<(string Key, TInvestGroup Group), Slot>();

    /// <summary>
    ///     The keys the windows are kept under, for the check that the token is not among them.
    /// </summary>
    internal IReadOnlyList<string> Keys
    {
        get
        {
            lock (_lock)
            {
                return [.. _slots.Keys.Select(slot => slot.Key).Distinct()];
            }
        }
    }

    /// <summary>
    ///     The key of a token: its SHA-256 in hexadecimal.
    /// </summary>
    public static string KeyOf(string token)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    /// <summary>
    ///     Counts a request of the group, or refuses it at once.
    /// </summary>
    /// <exception cref="ExchangePausedException">The budget of the group is spent, or the broker asked for a pause.</exception>
    public void Enter(string token, TInvestGroup group)
    {
        DateTimeOffset now = time.GetUtcNow();
        lock (_lock)
        {
            Slot slot = SlotOf(token, group);
            if (slot.PausedUntil > now)
            {
                throw new ExchangePausedException(slot.PausedUntil, group.ToString()) { Exchange = Exchange.TInvest };
            }

            while (slot.Sent.Count > 0 && slot.Sent.Peek() + Window <= now)
            {
                slot.Sent.Dequeue();
            }

            if (slot.Sent.Count >= Math.Max(limits.Of(group), 0))
            {
                DateTimeOffset retryAt = slot.Sent.Count > 0 ? slot.Sent.Peek() + Window : now + Window;
                throw new ExchangePausedException(retryAt, group.ToString()) { Exchange = Exchange.TInvest };
            }

            slot.Sent.Enqueue(now);
        }
    }

    /// <summary>
    ///     Pauses the group of the token after <c>RESOURCE_EXHAUSTED</c>: for the seconds of <c>x-ratelimit-reset</c>, from one
    ///     to 3600, and for a minute when the broker named none. Returns the moment the group may go again.
    /// </summary>
    public DateTimeOffset Pause(string token, TInvestGroup group, int? resetSeconds)
    {
        TimeSpan pause = resetSeconds is { } seconds ? TimeSpan.FromSeconds(Math.Clamp(seconds, (int)ShortestPause.TotalSeconds, (int)LongestPause.TotalSeconds)) : DefaultPause;
        DateTimeOffset until = time.GetUtcNow() + pause;
        lock (_lock)
        {
            Slot slot = SlotOf(token, group);
            if (until > slot.PausedUntil)
            {
                slot.PausedUntil = until;
            }

            return slot.PausedUntil;
        }
    }

    private Slot SlotOf(string token, TInvestGroup group)
    {
        (string, TInvestGroup) key = (KeyOf(token), group);
        if (!_slots.TryGetValue(key, out Slot? slot))
        {
            slot = new Slot();
            _slots[key] = slot;
        }

        return slot;
    }

    private sealed class Slot
    {
        public Queue<DateTimeOffset> Sent { get; } = new Queue<DateTimeOffset>();

        public DateTimeOffset PausedUntil { get; set; } = DateTimeOffset.MinValue;
    }
}
