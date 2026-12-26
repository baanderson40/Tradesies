using System;
using System.Threading;
using System.Threading.Tasks;

namespace Tradesies.Logic;

public static class NavReadyWait
{
    public static readonly TimeSpan Stall = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan Cap = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Wait until navigation is ready. A mesh build for a zone that was never built can take minutes, so the wait only gives up
    /// when the status stops changing (no new state, no progress) for <paramref name="stall"/>, or after <paramref name="cap"/> in total.
    /// </summary>
    public static async Task WaitAsync(Func<Task<NavStatus>> status, IClock clock, NavLog log, CancellationToken ct, TimeSpan? stall = null, TimeSpan? cap = null)
    {
        var stallLimit = stall ?? Stall;
        var capLimit = cap ?? Cap;
        var start = clock.UtcNow;
        var lastChange = start;
        var lastLog = start;
        (NavState, int) last = default;
        var first = true;
        log.Debug($"wait: navigation ready (gives up after {stallLimit.TotalSeconds:0}s without progress, {capLimit.TotalMinutes:0} min total)");
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var s = await status();
            if (s.Ready)
            {
                log.Debug($"wait done: navigation ready after {(clock.UtcNow - start).TotalMilliseconds:0}ms");
                return;
            }

            var now = clock.UtcNow;
            var key = (s.State, (int)(s.Progress * 100));
            if (first || key != last) { last = key; lastChange = now; first = false; }
            if (now - lastLog > TimeSpan.FromSeconds(10))
            {
                lastLog = now;
                log.Debug($"wait still: navigation ready ({(now - start).TotalSeconds:0}s) | {s.Text}");
            }

            if (now - lastChange > stallLimit)
            {
                log.Warn($"wait TIMEOUT: navigation ready, no progress for {stallLimit.TotalSeconds:0}s ({s.Text})");
                throw new TimeoutException($"navigation ready ({s.Text})");
            }

            if (now - start > capLimit)
            {
                log.Warn($"wait TIMEOUT: navigation ready after {capLimit.TotalMinutes:0} min ({s.Text})");
                throw new TimeoutException($"navigation ready ({s.Text})");
            }

            await clock.Delay(TimeSpan.FromMilliseconds(500), ct);
        }
    }
}
