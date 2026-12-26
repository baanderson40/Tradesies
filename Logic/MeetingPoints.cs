using System;
using System.Numerics;

namespace Tradesies.Logic;

/// <summary>Random standing points so two characters never land on top of each other.</summary>
public static class MeetingPoints
{
    /// <summary>Uniformly random point in a circle (same height as the centre).</summary>
    public static Vector3 InCircle(Vector3 center, float radius, Random rng)
    {
        var angle = rng.NextDouble() * Math.PI * 2;
        var r = Math.Sqrt(rng.NextDouble()) * Math.Max(0f, radius);
        return new Vector3(center.X + (float)(Math.Cos(angle) * r), center.Y, center.Z + (float)(Math.Sin(angle) * r));
    }

    /// <summary>Random point in the ring between <paramref name="minR"/> and <paramref name="maxR"/> around the centre.</summary>
    public static Vector3 InRing(Vector3 center, float minR, float maxR, Random rng)
    {
        if (maxR < minR) maxR = minR;
        var angle = rng.NextDouble() * Math.PI * 2;
        var r = Math.Sqrt(minR * (double)minR + rng.NextDouble() * (maxR * (double)maxR - minR * (double)minR));
        return new Vector3(center.X + (float)(Math.Cos(angle) * r), center.Y, center.Z + (float)(Math.Sin(angle) * r));
    }

    /// <summary>Width, in degrees, of the wedge on the approaching side that standing points are picked from.</summary>
    public const float ApproachArc = 145f;

    /// <summary>
    /// Random point between <paramref name="minR"/> and <paramref name="maxR"/> from the centre, inside a wedge of
    /// <paramref name="arcDegrees"/> centred on the direction from the centre toward <paramref name="from"/> (where the
    /// character is coming from), so it never has to run past the centre to reach it. With no usable direction
    /// (the character is on the centre) the whole circle is used.
    /// </summary>
    public static Vector3 InWedge(Vector3 center, Vector3 from, float minR, float maxR, float arcDegrees, Random rng)
    {
        var dx = from.X - center.X;
        var dz = from.Z - center.Z;
        if (dx * dx + dz * dz < 0.0001f) return InRing(center, minR, maxR, rng);
        if (maxR < minR) maxR = minR;
        var baseAngle = Math.Atan2(dz, dx);
        var half = arcDegrees * Math.PI / 360.0;
        var angle = baseAngle + (rng.NextDouble() * 2 - 1) * half;
        var r = Math.Sqrt(minR * (double)minR + rng.NextDouble() * (maxR * (double)maxR - minR * (double)minR));
        return new Vector3(center.X + (float)(Math.Cos(angle) * r), center.Y, center.Z + (float)(Math.Sin(angle) * r));
    }

    /// <summary>Ring limits around the first character: not stacked (at least 1.5y, less for tiny trade distances), still within trade range.</summary>
    public static (float Min, float Max) SeparationFor(float tradeDistance)
    {
        var max = Math.Max(1f, tradeDistance - 0.5f);
        var min = Math.Min(1.5f, max * 0.6f);
        return (min, max);
    }
}
