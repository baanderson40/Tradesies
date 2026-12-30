using System;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Tradesies.Logic;

namespace Tradesies.Game;

/// <summary>
/// Debug-only measurements of MappingTheRealm behavior (run with /tradesies navprobe while standing somewhere open).
/// Logs: busy flags during a walk, a stop followed at once by a new walk, arrival distance of PathToArea, and snapping.
/// </summary>
public static class NavProbe
{
    private static int running;

    public static void Start()
    {
        if (Interlocked.Exchange(ref running, 1) == 1) { Log.Warn("navprobe: already running"); return; }
        _ = Task.Run(async () =>
        {
            try { await Run(); }
            catch (Exception ex) { Log.Error("navprobe: failed", ex); }
            finally { Interlocked.Exchange(ref running, 0); }
        });
    }

    private static string Flags() => $"pathing={Nav.Client.IsPathing} moving={Nav.Client.IsMoving} pathfinding={Nav.Client.IsPathfinding} mine={Nav.Client.IsPathingForCaller}";

    private static async Task Sample(string label, INavRoute route, TimeSpan max)
    {
        var start = DateTime.UtcNow;
        while (!route.IsCompleted && DateTime.UtcNow - start < max)
        {
            var (flags, d) = await Fw.Run(() => (Flags(), Plugin.ObjectsLocalPlayer()?.Position ?? Vector3.Zero));
            Log.Info($"navprobe: {label} t={(DateTime.UtcNow - start).TotalSeconds:0.0}s {flags} pos={d}");
            await Task.Delay(500);
        }

        Log.Info($"navprobe: {label} route completed={route.IsCompleted} faulted={route.Completion.IsFaulted} cancelled={route.Completion.IsCanceled}");
    }

    private static async Task Run()
    {
        var status = await Fw.Run(Nav.Status);
        Log.Info($"navprobe: status {status.State} '{status.Text}'");
        if (!status.Ready)
        {
            // A zone that was never built can take minutes: wait with progress logging, then run the probe.
            await NavReadyWait.WaitAsync(() => Fw.Run(Nav.Status), new SystemClock(), new NavLog(Log.Info, Log.Debug, Log.Warn), CancellationToken.None, report: t => Nav.WaitText = t);
            Log.Info("navprobe: navigation ready, starting the measurements");
        }
        var nav = new Mtr.MtrNavigator(Nav.Client);
        var origin = await Fw.Run(() => Plugin.ObjectsLocalPlayer()!.Position);
        var a = origin + new Vector3(8, 0, 0);
        var b = origin + new Vector3(-8, 0, 0);
        var snapA = await Fw.Run(() => Nav.NearestPoint(a, 2f, 4f));
        var snapB = await Fw.Run(() => Nav.NearestPoint(b, 2f, 4f));
        Log.Info($"navprobe: snap a={snapA?.ToString() ?? "null"} b={snapB?.ToString() ?? "null"}");
        var ta = snapA ?? a;
        var tb = snapB ?? b;

        // 1. busy flags during a plain walk
        var r1 = await Fw.Run(() => nav.StartMoveTo(ta));
        await Sample("walk1", r1, TimeSpan.FromSeconds(15));
        Log.Info($"navprobe: walk1 ended {Vector3.Distance(await Fw.Run(() => Plugin.ObjectsLocalPlayer()!.Position), ta):0.00}y from the target");

        // 2. stop and start again at once: does it say Busy?
        var r2 = await Fw.Run(() => nav.StartMoveTo(tb));
        await Task.Delay(1000);
        await await Fw.Run(r2.CancelAsync);
        Log.Info($"navprobe: after StopAsync, route2 completed={r2.IsCompleted}");
        try
        {
            var r3 = await Fw.Run(() => nav.StartMoveTo(ta));
            await Task.Delay(1500);
            Log.Info($"navprobe: back-to-back start: route3 completed={r3.IsCompleted} faulted={r3.Completion.IsFaulted}");
            if (r3.Completion.IsFaulted) Log.Warn($"navprobe: back-to-back start failed: {r3.Completion.Exception!.GetBaseException().Message}");
            await await Fw.Run(r3.CancelAsync);
        }
        catch (Exception ex) { Log.Warn($"navprobe: back-to-back start threw: {ex.Message}"); }

        // 3. PathToArea radius 5: where does it stop?
        var r4 = await Fw.Run(() => nav.StartMoveNear(tb, 5f));
        await Sample("area5", r4, TimeSpan.FromSeconds(15));
        var d5 = Vector3.Distance(await Fw.Run(() => Plugin.ObjectsLocalPlayer()!.Position), tb);
        Log.Info($"navprobe: PathToArea radius 5 ended {d5:0.0}y from the center");

        // 4. snapping on a ring of points
        var hits = 0;
        const int n = 20;
        for (var i = 0; i < n; i++)
        {
            var ang = i * MathF.PI * 2 / n;
            var p = origin + new Vector3(MathF.Cos(ang) * 6, 0, MathF.Sin(ang) * 6);
            if (await Fw.Run(() => Nav.NearestPoint(p, 2f, 4f)) != null) hits++;
        }

        Log.Info($"navprobe: snapped {hits}/{n} ring points");
        await Fw.Run(Nav.Stop);
        Log.Info("navprobe: done");
    }
}
