using System;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace Tradesies.Logic;

/// <summary>
/// The walking loops: get near a point, or stand on an exact point, with stuck detection and restarts.
/// Knows nothing about the game: the navigator, game thread, player position and clock are passed in.
/// </summary>
public sealed class WalkController(INavigator nav, IGameThread game, Func<Vector3> position, IClock clock, NavLog log)
{
    public static readonly TimeSpan NearTimeout = TimeSpan.FromSeconds(90);
    public static readonly TimeSpan ExactTimeout = TimeSpan.FromSeconds(45);
    public static readonly TimeSpan StuckAfter = TimeSpan.FromSeconds(5);
    public const float ExactArrival = 0.7f;
    public const int MaxStuckRestarts = 2;
    public const int MaxBusyRetries = 3;

    /// <summary>Walk to within <paramref name="tolerance"/> of the target, then stop.</summary>
    public async Task MoveNearAsync(Vector3 target, float tolerance, CancellationToken ct)
    {
        log.Info($"travel: moving near {target} (tol {tolerance})");
        var busyRetries = 0;
        var route = await Start(() => nav.StartMoveNear(target, tolerance));
        try
        {
            var started = clock.UtcNow;
            await clock.Delay(TimeSpan.FromMilliseconds(500), ct);
            log.Debug("wait: reach rendezvous (timeout 90s)");
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var d = Vector3.Distance(await game.Run(position), target);
                if (route.IsCompleted)
                {
                    var err = Fault(route);
                    if (err == null) break;
                    if (err.Code == NavException.Busy && busyRetries < MaxBusyRetries && d > tolerance)
                    {
                        busyRetries++;
                        log.Warn($"travel: navigation busy ({err.Message}); retrying {busyRetries}/{MaxBusyRetries}");
                        await clock.Delay(TimeSpan.FromMilliseconds(700), ct);
                        route = await Start(() => nav.StartMoveNear(target, tolerance));
                        continue;
                    }

                    throw err;
                }

                if (d <= tolerance) break;
                if (clock.UtcNow - started > NearTimeout)
                {
                    log.Warn("wait TIMEOUT: reach rendezvous after 90s");
                    throw new TimeoutException("reach rendezvous");
                }

                await clock.Delay(TimeSpan.FromMilliseconds(300), ct);
            }
        }
        finally { await Cancel(route); }

        log.Debug($"travel: arrived, distance {Vector3.Distance(await game.Run(position), target):0.0}");
    }

    /// <summary>
    /// Walk to this exact point and stop there. With a <paramref name="partner"/>, getting stuck (or timing out) while
    /// already within <paramref name="partnerRange"/> of them counts as arrived. A stuck walk is restarted up to twice.
    /// </summary>
    public async Task MoveToExactAsync(Vector3 target, CancellationToken ct, Vector3? partner = null, float partnerRange = 0f)
    {
        var restarts = 0;
        var busyRetries = 0;
        var route = await Start(() => nav.StartMoveTo(target));
        try
        {
            await clock.Delay(TimeSpan.FromMilliseconds(500), ct);
            var started = clock.UtcNow;
            var lastLog = started;
            var lastMove = started;
            var lastPos = await game.Run(position);
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                await clock.Delay(TimeSpan.FromMilliseconds(300), ct);
                var pos = await game.Run(position);
                var dTarget = Vector3.Distance(pos, target);
                var dPartner = partner is { } pp ? Vector3.Distance(pos, pp) : -1f;
                var now = clock.UtcNow;

                if (route.IsCompleted)
                {
                    var err = Fault(route);
                    if (err == null) break;
                    if (err.Code == NavException.Busy && busyRetries < MaxBusyRetries && dTarget > ExactArrival)
                    {
                        busyRetries++;
                        log.Warn($"travel: navigation busy ({err.Message}); retrying {busyRetries}/{MaxBusyRetries}");
                        await clock.Delay(TimeSpan.FromMilliseconds(700), ct);
                        route = await Start(() => nav.StartMoveTo(target));
                        lastMove = clock.UtcNow;
                        lastPos = pos;
                        continue;
                    }

                    throw err;
                }

                if (dTarget <= ExactArrival) break;
                if (Vector3.Distance(pos, lastPos) > 0.3f) { lastPos = pos; lastMove = now; }
                if (now - lastLog > TimeSpan.FromSeconds(10))
                {
                    lastLog = now;
                    log.Debug($"travel: walking to the meeting point: {dTarget:0.0}y to go, {(partner != null ? $"{dPartner:0.0}y from the partner, " : "")}route running, still for {(now - lastMove).TotalSeconds:0}s");
                }

                var stuck = now - lastMove > StuckAfter;
                var timedOut = now - started > ExactTimeout;
                if (!stuck && !timedOut) continue;
                var inRange = partner != null && dPartner >= 0 && dPartner <= partnerRange;
                if (inRange)
                {
                    log.Info($"travel: {(stuck ? "stuck" : "slow")} {dTarget:0.0}y from the meeting point but {dPartner:0.0}y from the partner (in trade range): counting as arrived");
                    break;
                }

                if (stuck && restarts < MaxStuckRestarts)
                {
                    restarts++;
                    log.Warn($"travel: stuck {dTarget:0.0}y from the meeting point for 5s; restarting the walk ({restarts}/{MaxStuckRestarts})");
                    await Cancel(route);
                    await clock.Delay(TimeSpan.FromMilliseconds(500), ct);
                    route = await Start(() => nav.StartMoveTo(target));
                    lastMove = clock.UtcNow;
                    lastPos = pos;
                    continue;
                }

                throw new TimeoutException($"reach meeting point ({dTarget:0.0}y short, {(partner != null ? $"{dPartner:0.0}y from the partner" : "no partner")})");
            }
        }
        finally { await Cancel(route); }

        log.Debug($"travel: arrived, {Vector3.Distance(await game.Run(position), target):0.0}y from the point");
    }

    private async Task<INavRoute> Start(Func<INavRoute> start)
    {
        try { return await game.Run(start); }
        catch (NavException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { throw new NavException(NavException.StartFailed, $"could not start navigation: {ex.Message}"); }
    }

    /// <summary>The failure of a finished route, or null if it ended normally.</summary>
    private static NavException? Fault(INavRoute route)
    {
        var t = route.Completion;
        if (t.IsCanceled) return new NavException(NavException.Cancelled, "navigation was cancelled by another caller");
        if (!t.IsFaulted) return null;
        var ex = t.Exception!.GetBaseException();
        return ex as NavException ?? new NavException(NavException.StartFailed, ex.Message);
    }

    /// <summary>Stop a running route and give it a moment to leave the queue, so the next start is not rejected as busy.</summary>
    private async Task Cancel(INavRoute route)
    {
        if (route.IsCompleted) return;
        try { await await game.Run(route.CancelAsync); }
        catch (Exception ex) { log.Debug($"nav: stop failed: {ex.Message}"); }
        if (!route.IsCompleted) await Task.WhenAny(route.Completion, clock.Delay(TimeSpan.FromSeconds(3), CancellationToken.None));
        log.Debug("nav: stop");
    }
}
