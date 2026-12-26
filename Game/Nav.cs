using System;
using System.Numerics;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;

namespace Tradesies.Game;

/// <summary>vnavmesh IPC wrapper.</summary>
public static class Nav
{
    private static ICallGateSubscriber<bool>? isReady;
    private static ICallGateSubscriber<Vector3, bool, float, bool>? moveClose;
    private static ICallGateSubscriber<Vector3, bool, bool>? moveTo;
    private static ICallGateSubscriber<Vector3, float, float, Vector3?>? nearest;
    private static ICallGateSubscriber<bool>? pathfinding;
    private static ICallGateSubscriber<bool>? running;
    private static ICallGateSubscriber<object>? stop;

    public static void Init()
    {
        var pi = Plugin.PluginInterface;
        isReady = pi.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady");
        moveClose = pi.GetIpcSubscriber<Vector3, bool, float, bool>("vnavmesh.SimpleMove.PathfindAndMoveCloseTo");
        moveTo = pi.GetIpcSubscriber<Vector3, bool, bool>("vnavmesh.SimpleMove.PathfindAndMoveTo");
        nearest = pi.GetIpcSubscriber<Vector3, float, float, Vector3?>("vnavmesh.Query.Mesh.NearestPoint");
        pathfinding = pi.GetIpcSubscriber<bool>("vnavmesh.SimpleMove.PathfindInProgress");
        running = pi.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning");
        stop = pi.GetIpcSubscriber<object>("vnavmesh.Path.Stop");
    }

    public static bool Available
    {
        get
        {
            try { return isReady!.InvokeFunc(); }
            catch (IpcNotReadyError) { return false; }
            catch (Exception ex) { Log.Debug($"nav: IsReady failed: {ex.Message}"); return false; }
        }
    }

    public static bool Busy
    {
        get
        {
            try { return pathfinding!.InvokeFunc() || running!.InvokeFunc(); }
            catch { return false; }
        }
    }

    public static bool MoveCloseTo(Vector3 target, float range)
    {
        try
        {
            var ok = moveClose!.InvokeFunc(target, false, range);
            Log.Debug($"nav: MoveCloseTo {target} range={range} -> {ok}");
            return ok;
        }
        catch (Exception ex)
        {
            Log.Error("nav: MoveCloseTo failed (is vnavmesh installed?)", ex);
            return false;
        }
    }

    /// <summary>Walk to this exact point.</summary>
    public static bool MoveTo(Vector3 target)
    {
        try
        {
            var ok = moveTo!.InvokeFunc(target, false);
            Log.Debug($"nav: MoveTo {target} -> {ok}");
            return ok;
        }
        catch (Exception ex)
        {
            Log.Error("nav: MoveTo failed (is vnavmesh installed?)", ex);
            return false;
        }
    }

    /// <summary>Closest walkable point on the navmesh, or null if none is near.</summary>
    public static Vector3? NearestPoint(Vector3 p, float halfExtentXZ, float halfExtentY)
    {
        try { return nearest!.InvokeFunc(p, halfExtentXZ, halfExtentY); }
        catch (Exception ex) { Log.Debug($"nav: NearestPoint failed: {ex.Message}"); return null; }
    }

    public static void Stop()
    {
        try { stop!.InvokeAction(); Log.Debug("nav: stop"); }
        catch (Exception ex) { Log.Debug($"nav: stop failed: {ex.Message}"); }
    }
}
