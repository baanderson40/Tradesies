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
    public static async Task WaitAsync(Func<Task<NavStatus>> status, IClock clock, NavLog log, CancellationToken ct,
        TimeSpan? stall = null, TimeSpan? cap = null, Action<string?>? report = null)
    {
        var stallLimit = stall ?? Stall;
        var capLimit = cap ?? Cap;
        var start = clock.UtcNow;
        var lastChange = start;
        var lastLog = start;
        var lastLoggedPercent = -100;
        NavState? lastLoggedState = null;
        (NavState, int) last = default;
        var first = true;
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var s = await status();
                var now = clock.UtcNow;
                if (s.Ready)
                {
                    if (!first) log.Info($"navigation: ready after {(now - start).TotalSeconds:0}s");
                    else log.Debug("wait done: navigation ready after 0ms");
                    return;
                }

                var percent = (int)(s.Progress * 100);
                var key = (s.State, percent);
                if (first || key != last) { last = key; lastChange = now; }
                if (first)
                {
                    log.Info($"navigation: waiting for it to be ready ({s.Text}); gives up after {stallLimit.TotalSeconds:0}s without progress or {capLimit.TotalMinutes:0} min in total");
                    first = false;
                    lastLog = now;
                    lastLoggedPercent = percent;
                    lastLoggedState = s.State;
                }
                else if (s.State != lastLoggedState || Math.Abs(percent - lastLoggedPercent) >= 5 || now - lastLog >= TimeSpan.FromSeconds(10))
                {
                    log.Info($"navigation: {s.Text} ({(now - start).TotalSeconds:0}s)");
                    lastLog = now;
                    lastLoggedPercent = percent;
                    lastLoggedState = s.State;
                }

                report?.Invoke($"{s.Text} ({(now - start).TotalSeconds:0}s)");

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
        finally { report?.Invoke(null); }
    }
}
