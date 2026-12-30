using System;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Tradesies.Game.Mtr;
using Tradesies.Logic;

namespace Tradesies.Game;

/// <summary>Runs code on the framework thread for the game-free walking logic.</summary>
public sealed class FrameworkThread : IGameThread
{
    public Task<T> Run<T>(Func<T> f) => Fw.Run(f);
}

/// <summary>Navigation through MappingTheRealm: readiness, walking, snapping.</summary>
public static class Nav
{
    private static MtrClient? client;
    private static MtrNavigator? navigator;
    private static WalkController? walker;
    private static NavStatus cached = new(NavState.Missing, "not checked");
    private static DateTime cachedAt = DateTime.MinValue;
    private static INavRoute? nudge;

    /// <summary>Set while a walk is waiting for navigation to become ready (shown in the window).</summary>
    public static volatile string? WaitText;

    public static void Init()
    {
        client = new MtrClient(Plugin.PluginInterface);
        navigator = new MtrNavigator(client);
        walker = new WalkController(navigator, new FrameworkThread(),
            () => Plugin.ObjectsLocalPlayer()?.Position ?? Vector3.Zero, new SystemClock(),
            new NavLog(Log.Info, Log.Debug, Log.Warn));
    }

    public static MtrClient Client => client!;

    public static WalkController Walker => walker!;

    /// <summary>Readiness of MappingTheRealm and the mesh for the current zone. Framework thread. Cached for half a second.</summary>
    public static NavStatus Status()
    {
        if (DateTime.UtcNow - cachedAt < TimeSpan.FromMilliseconds(500)) return cached;
        cached = Read();
        cachedAt = DateTime.UtcNow;
        return cached;
    }

    private static NavStatus Read()
    {
        try
        {
            if (!client!.IsAvailable) return NavReadiness.Evaluate(false, 0, false, null, 0);
            var v = client.ApiVersion;
            var ready = client.IsReady;
            var m = client.GetMeshStatus();
            return NavReadiness.Evaluate(true, v, ready, new MeshInfo(m.TerritoryId, m.GroundReady, m.IsBuilding, m.Progress), Plugin.ClientState.TerritoryType);
        }
        catch (Exception ex)
        {
            Log.Debug($"nav: status failed: {ex.Message}");
            return new NavStatus(NavState.Missing, "MappingTheRealm is not answering");
        }
    }

    public static bool Available => Status().Ready;

    /// <summary>Closest walkable point on the navmesh, or null if none is near.</summary>
    public static Vector3? NearestPoint(Vector3 p, float halfExtentXZ, float halfExtentY)
    {
        try { return navigator!.NearestPoint(p, halfExtentXZ, halfExtentY); }
        catch (Exception ex) { Log.Debug($"nav: NearestPoint failed: {ex.Message}"); return null; }
    }

    /// <summary>True while a step started with <see cref="NudgeToward"/> is still walking. Framework thread.</summary>
    public static bool NudgeActive => nudge is { IsCompleted: false };

    /// <summary>Start a short walk toward a point and return at once (framework thread). Does nothing while a nudge is walking.</summary>
    public static void NudgeToward(Vector3 target, float range)
    {
        if (NudgeActive) return;
        try
        {
            nudge = navigator!.StartMoveNear(target, range);
            Log.Debug($"nav: nudge toward {target} range={range}");
        }
        catch (Exception ex) { Log.Warn($"nav: nudge failed: {ex.Message}"); nudge = null; }
    }

    /// <summary>Stop only a walk we started ourselves (a nudge). Never touches a route somebody else started.</summary>
    public static void StopNudge()
    {
        if (!NudgeActive) return;
        Stop();
        nudge = null;
    }

    /// <summary>Stop all navigation (end of session or user stop). Framework thread.</summary>
    public static void Stop()
    {
        try { client!.Stop(); Log.Debug("nav: stop"); }
        catch (Exception ex) { Log.Debug($"nav: stop failed: {ex.Message}"); }
    }
}
