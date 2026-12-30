using System;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace Tradesies.Logic;

/// <summary>A navigation request failed. <see cref="Code"/> is MappingTheRealm's route failure code ("Busy", "NoPath", ...).</summary>
public sealed class NavException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;

    public const string Busy = "Busy";
    public const string Cancelled = "Cancelled";
    public const string StartFailed = "StartFailed";
}

/// <summary>A route that has been started. The task completes when the walk ends: normally on arrival, faulted on failure, cancelled when stopped.</summary>
public interface INavRoute
{
    Task Completion { get; }

    bool IsCompleted { get; }

    /// <summary>Ask the navigator to stop this route. Does not wait for it to unwind.</summary>
    Task CancelAsync();
}

/// <summary>Walking and snapping on the navmesh. Every member is called on the game's framework thread.</summary>
public interface INavigator
{
    /// <summary>Walk to within <paramref name="range"/> of the target.</summary>
    INavRoute StartMoveNear(Vector3 target, float range);

    /// <summary>Walk to this exact point.</summary>
    INavRoute StartMoveTo(Vector3 target);

    /// <summary>Closest walkable point, or null if none is near.</summary>
    Vector3? NearestPoint(Vector3 p, float halfExtentXZ, float halfExtentY);
}

/// <summary>Runs code on the game thread.</summary>
public interface IGameThread
{
    Task<T> Run<T>(Func<T> f);
}

public interface IClock
{
    DateTime UtcNow { get; }

    Task Delay(TimeSpan span, CancellationToken ct);
}

public sealed class SystemClock : IClock
{
    public DateTime UtcNow => DateTime.UtcNow;

    public Task Delay(TimeSpan span, CancellationToken ct) => Task.Delay(span, ct);
}

public sealed record NavLog(Action<string> Info, Action<string> Debug, Action<string> Warn)
{
    public static NavLog None { get; } = new(_ => { }, _ => { }, _ => { });
}

public enum NavState { Missing, NotReady, Building, Ready }

public sealed record NavStatus(NavState State, string Text, float Progress = 0f)
{
    public bool Ready => State == NavState.Ready;

    public bool Installed => State != NavState.Missing;
}

/// <summary>Mesh readiness as reported by MappingTheRealm's GetMeshStatus.</summary>
public readonly record struct MeshInfo(uint TerritoryId, bool GroundReady, bool IsBuilding, float Progress);

public static class NavReadiness
{
    public const int MinApiVersion = 1;

    /// <summary>Turn the raw IPC answers into one status. Ready needs the plugin, a ready state, and a ground mesh for the zone we stand in.</summary>
    public static NavStatus Evaluate(bool installed, int apiVersion, bool isReady, MeshInfo? mesh, uint currentTerritory)
    {
        if (!installed) return new NavStatus(NavState.Missing, "MappingTheRealm is not installed or not loaded");
        if (apiVersion < MinApiVersion) return new NavStatus(NavState.Missing, $"MappingTheRealm IPC version {apiVersion} is too old (need {MinApiVersion})");
        if (!isReady) return new NavStatus(NavState.NotReady, "waiting for the game (loading or zoning)");
        if (mesh is not { } m) return new NavStatus(NavState.NotReady, "no mesh information yet");
        if (m.TerritoryId != currentTerritory) return new NavStatus(NavState.NotReady, "mesh is for another zone");
        if (m.IsBuilding) return new NavStatus(NavState.Building, $"building the mesh ({m.Progress * 100:0}%)", m.Progress);
        if (!m.GroundReady) return new NavStatus(NavState.Building, "ground mesh not ready", m.Progress);
        return new NavStatus(NavState.Ready, "ready");
    }
}
