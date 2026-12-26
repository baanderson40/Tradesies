using System;
using System.Threading;
using System.Threading.Tasks;

namespace Tradesies.Game;

/// <summary>Helpers to run game-state code on the framework thread and wait for conditions.</summary>
public static class Fw
{
    public static Task<T> Run<T>(Func<T> f) => Plugin.Framework.RunOnFrameworkThread(f);
    public static Task Run(Action a) => Plugin.Framework.RunOnFrameworkThread(a);

    /// <summary>Poll <paramref name="pred"/> on the framework thread until true; throws TimeoutException.</summary>
    public static async Task WaitUntil(Func<bool> pred, TimeSpan timeout, string what, CancellationToken ct, int pollMs = 150,
                                       Func<string>? describe = null)
    {
        var start = DateTime.UtcNow;
        var lastProgress = DateTime.UtcNow;
        Log.Debug($"wait: {what} (timeout {timeout.TotalSeconds:0}s)");
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (await Run(pred).ConfigureAwait(false))
            {
                Log.Debug($"wait done: {what} after {(DateTime.UtcNow - start).TotalMilliseconds:0}ms");
                return;
            }

            // Progress line every 10s so long waits are never silent.
            if (DateTime.UtcNow - lastProgress > TimeSpan.FromSeconds(10))
            {
                lastProgress = DateTime.UtcNow;
                var state = describe != null ? await Run(describe).ConfigureAwait(false) : "";
                Log.Debug($"wait still: {what} ({(DateTime.UtcNow - start).TotalSeconds:0}s){(state.Length > 0 ? " | " + state : "")}");
            }

            if (DateTime.UtcNow - start > timeout)
            {
                Log.Warn($"wait TIMEOUT: {what} after {timeout.TotalSeconds:0}s");
                throw new TimeoutException(what);
            }

            await Task.Delay(pollMs, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Repeatedly run an action-returning-bool until it reports success (e.g. click when addon ready).</summary>
    public static Task Retry(Func<bool> attempt, TimeSpan timeout, string what, CancellationToken ct, int pollMs = 250)
        => WaitUntil(attempt, timeout, what, ct, pollMs);

    /// <summary>Poll until the producer returns non-null.</summary>
    public static async Task<T> WaitFor<T>(Func<T?> get, TimeSpan timeout, string what, CancellationToken ct) where T : class
    {
        T? found = null;
        await WaitUntil(() => (found = get()) != null, timeout, what, ct, 250);
        return found!;
    }

    public static async Task Delay(int ms, CancellationToken ct) => await Task.Delay(ms, ct).ConfigureAwait(false);
}
