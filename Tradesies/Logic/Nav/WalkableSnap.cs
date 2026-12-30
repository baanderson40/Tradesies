using System;
using System.Numerics;
using System.Threading.Tasks;

namespace Tradesies.Logic;

public static class WalkableSnap
{
    /// <summary>Snap a random pick to the navmesh; tries a few picks (preferred area first, then the fallback), then uses the last raw one.</summary>
    public static async Task<Vector3> PickWalkable(Func<Vector3> pick, Func<Vector3>? fallback, Func<Vector3, Task<Vector3?>> snap, NavLog log, int tries = 6)
    {
        var p = pick();
        for (var i = 0; i < tries; i++)
        {
            p = pick();
            if (await snap(p) is { } s) return s;
        }

        if (fallback != null)
        {
            log.Debug("meet: no walkable point on the approach side, trying the whole circle");
            for (var i = 0; i < tries; i++)
            {
                p = fallback();
                if (await snap(p) is { } s) return s;
            }
        }

        log.Warn($"meet: no walkable point found near {p}; using it unsnapped");
        return p;
    }
}
