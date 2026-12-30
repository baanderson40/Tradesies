using System;
using System.Threading;
using System.Threading.Tasks;

namespace Tradesies.Logic;

public static class NavReadyWait
{
    /// <summary>Longest wait without any change while the plugin is not building (not installed, zoning).</summary>
    public static readonly TimeSpan Stall = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Longest wait without any change while a mesh is building. The build reports several phases and can sit at 0% for a
    /// minute or more (one was seen at 49 s), so this is much longer than <see cref="Stall"/>.
    /// </summary>
    public static readonly TimeSpan BuildStall = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan Cap = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Wait until navigation is ready. A mesh build for a zone that was never built can take minutes, so the wait only gives up
    /// when the status stops changing (no new state, no progress) for <paramref name="stall"/> (<paramref name="buildStall"/> while building),
    /// or after <paramref name="cap"/> in total.
    /// </summary>
    public static async Task WaitAsync(Func<Task<NavStatus>> status, IClock clock, NavLog log, CancellationToken ct,
        TimeSpan? stall = null, TimeSpan? cap = null, Action<string?>? report = null, TimeSpan? buildStall = null)
    {
        var stallLimit = stall ?? Stall;
        var capLimit = cap ?? Cap;
        var buildLimit = buildStall ?? BuildStall;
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
                    log.Info($"navigation: waiting for it to be ready ({s.Text}); gives up after {stallLimit.TotalSeconds:0}s without progress ({buildLimit.TotalMinutes:0} min while building) or {capLimit.TotalMinutes:0} min in total");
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

                var limit = s.State == NavState.Building ? buildLimit : stallLimit;
                if (now - lastChange > limit)
                {
                    log.Warn($"wait TIMEOUT: navigation ready, no progress for {limit.TotalSeconds:0}s ({s.Text})");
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
