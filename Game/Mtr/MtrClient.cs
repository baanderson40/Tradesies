using System;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;
using Tradesies.Logic;

using MeshStatus = (uint TerritoryId, bool GroundReady, bool FlightReady, bool JumpsReady, bool IsBuilding, float Progress);

namespace Tradesies.Game.Mtr;

/// <summary>
/// The part of MappingTheRealm's IPC that Tradesies uses (same channel names and signatures as MappingTheRealm's own client).
/// Route calls return the plugin's Task; call them on the framework thread.
/// </summary>
public sealed class MtrClient
{
    private readonly ICallGateSubscriber<int> version;
    private readonly ICallGateSubscriber<bool> isReady;
    private readonly ICallGateSubscriber<bool> isPathing;
    private readonly ICallGateSubscriber<bool> isMoving;
    private readonly ICallGateSubscriber<bool> isPathfinding;
    private readonly ICallGateSubscriber<MeshStatus> meshStatus;
    private readonly ICallGateSubscriber<Vector3, float, float, Vector3?> nearest;
    private readonly ICallGateSubscriber<Vector3, bool, MovementOptions?, Task> moveWithOptions;
    private readonly ICallGateSubscriber<uint, Vector3, float, bool, MovementOptions?, Task> pathToArea;
    private readonly ICallGateSubscriber<(string Code, string Message, string Report)> lastFailure;
    private readonly ICallGateSubscriber<bool> isPathingForCaller;
    private readonly ICallGateSubscriber<Task> stopAsync;
    private readonly ICallGateSubscriber<object> stop;

    public MtrClient(IDalamudPluginInterface pi)
    {
        version = pi.GetIpcSubscriber<int>("MappingTheRealm.ApiVersion");
        isReady = pi.GetIpcSubscriber<bool>("MappingTheRealm.IsReady");
        isPathing = pi.GetIpcSubscriber<bool>("MappingTheRealm.IsPathing");
        isMoving = pi.GetIpcSubscriber<bool>("MappingTheRealm.IsMoving");
        isPathfinding = pi.GetIpcSubscriber<bool>("MappingTheRealm.IsPathfinding");
        isPathingForCaller = pi.GetIpcSubscriber<bool>("MappingTheRealm.IsPathingForCaller");
        meshStatus = pi.GetIpcSubscriber<MeshStatus>("MappingTheRealm.GetMeshStatus");
        nearest = pi.GetIpcSubscriber<Vector3, float, float, Vector3?>("MappingTheRealm.GetNearestPointOnMesh");
        moveWithOptions = pi.GetIpcSubscriber<Vector3, bool, MovementOptions?, Task>("MappingTheRealm.MoveToWithOptions");
        pathToArea = pi.GetIpcSubscriber<uint, Vector3, float, bool, MovementOptions?, Task>("MappingTheRealm.PathToArea");
        lastFailure = pi.GetIpcSubscriber<(string Code, string Message, string Report)>("MappingTheRealm.GetLastRouteFailure");
        stopAsync = pi.GetIpcSubscriber<Task>("MappingTheRealm.StopAsync");
        stop = pi.GetIpcSubscriber<object>("MappingTheRealm.Stop");
    }

    /// <summary>MappingTheRealm is loaded and answering.</summary>
    public bool IsAvailable => version.HasFunction;

    public int ApiVersion => version.InvokeFunc();
    public bool IsReady => isReady.InvokeFunc();
    public bool IsPathing => isPathing.InvokeFunc();
    public bool IsMoving => isMoving.InvokeFunc();
    public bool IsPathfinding => isPathfinding.InvokeFunc();
    public bool IsPathingForCaller => isPathingForCaller.InvokeFunc();
    public MeshStatus GetMeshStatus() => meshStatus.InvokeFunc();
    public Vector3? GetNearestPointOnMesh(Vector3 p, float xz, float y) => nearest.InvokeFunc(p, xz, y);
    public (string Code, string Message, string Report) GetLastRouteFailure() => lastFailure.InvokeFunc();

    public Task MoveTo(Vector3 point, bool fly, MovementOptions options) => moveWithOptions.InvokeFunc(point, fly, options);

    public Task PathToArea(uint territory, Vector3 center, float radius, bool includeHeight, MovementOptions options) =>
        pathToArea.InvokeFunc(territory, center, radius, includeHeight, options);

    public Task StopAsync() => stopAsync.InvokeFunc();

    /// <summary>Synchronous stop; safe when MappingTheRealm is gone.</summary>
    public void Stop()
    {
        try { stop.InvokeAction(); }
        catch (IpcNotReadyError) { }
    }
}
