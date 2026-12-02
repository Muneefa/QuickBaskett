using System.Collections.Concurrent;

namespace QuickBasket.Api.Services;

public sealed class AssistantDailyQuota(int dailyLimit)
{
    private readonly ConcurrentDictionary<(Guid UserId, DateOnly Day), Counter> _counters = new();
    private int _lastPrunedDay = DateOnly.FromDateTime(DateTime.UtcNow).DayNumber;

    public bool TryConsume(Guid userId)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (today.DayNumber != Volatile.Read(ref _lastPrunedDay) && Interlocked.Exchange(ref _lastPrunedDay, today.DayNumber) != today.DayNumber)
        {
            foreach (var key in _counters.Keys)
                if (key.Day < today) _counters.TryRemove(key, out _);
        }

        var counter = _counters.GetOrAdd((userId, today), _ => new Counter());
        lock (counter)
        {
            if (counter.Count >= dailyLimit) return false;
            counter.Count++;
            return true;
        }
    }

    private sealed class Counter
    {
        public int Count { get; set; }
    }
}
