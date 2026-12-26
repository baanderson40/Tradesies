using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Tradesies.Logic;

/// <summary>
/// Right after login (for example waking up in an inn room) the game plays a short animation that blocks commands such as a teleport.
/// This waits for it to end. It never throws on a timeout: after the cap it logs and lets the caller carry on.
/// </summary>
public static class LoginLockWait
{
    public static readonly TimeSpan Cap = TimeSpan.FromSeconds(60);

    /// <summary>Wait until <paramref name="lockedBy"/> returns nothing. Returns true if the lock cleared (or was never there), false at the cap.</summary>
    public static async Task<bool> WaitAsync(Func<Task<IReadOnlyList<string>>> lockedBy, IClock clock, NavLog log, CancellationToken ct, TimeSpan? cap = null)
    {
        var limit = cap ?? Cap;
        var now = await lockedBy();
        if (now.Count == 0) return true;

        var start = clock.UtcNow;
        var lastLog = start;
        log.Info($"login lock: {string.Join(", ", now)} set; waiting for it to clear (up to {limit.TotalSeconds:0}s)");
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            await clock.Delay(TimeSpan.FromMilliseconds(250), ct);
            now = await lockedBy();
            var t = clock.UtcNow;
            if (now.Count == 0)
            {
                log.Info($"login lock: cleared after {(t - start).TotalSeconds:0.0}s");
                return true;
            }

            if (t - start > limit)
            {
                log.Warn($"login lock: still set after {limit.TotalSeconds:0}s ({string.Join(", ", now)}); carrying on");
                return false;
            }

            if (t - lastLog >= TimeSpan.FromSeconds(10))
            {
                lastLog = t;
                log.Debug($"login lock: still set ({string.Join(", ", now)}) after {(t - start).TotalSeconds:0}s");
            }
        }
    }
}
