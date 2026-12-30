using System.Numerics;
using Lumina.Excel.Sheets;

namespace Tradesies.Game;

public sealed record Rendezvous(string Name, uint TerritoryId, uint AetheryteId, Vector3? Override);

/// <summary>
/// Starter-city rendezvous points. Uses the hardcoded position; falls back to the aetheryte position if none is set.
/// </summary>
public static class Cities
{
    // Meeting spots (Skywatcher NPC positions in each city).
    public static readonly Rendezvous Limsa = new("Limsa Lominsa", 129, 8, new Vector3(-82.87f, 18.00f, 23.06f));
    public static readonly Rendezvous Gridania = new("Gridania", 132, 2, new Vector3(-13.69f, -2.84f, 7.95f));
    public static readonly Rendezvous Uldah = new("Ul'dah", 130, 9, new Vector3(-115.16f, 4.00f, -107.35f));

    public static Rendezvous Get(City c) => c switch
    {
        City.Gridania => Gridania,
        City.Uldah => Uldah,
        _ => Limsa,
    };

    public static Rendezvous Get(string? name) => name switch
    {
        nameof(City.Gridania) => Gridania,
        nameof(City.Uldah) => Uldah,
        _ => Limsa,
    };

    /// <summary>Position of the city's main (world-change) aetheryte, ignoring the meeting spot override.</summary>
    public static Vector3? AetherytePosition(Rendezvous r) => Position(r with { Override = null });

    /// <summary>World position for the rendezvous (override, else the aetheryte's position).</summary>
    public static Vector3? Position(Rendezvous r)
    {
        if (r.Override is { } o) return o;
        var sheet = Plugin.Data.GetExcelSheet<Aetheryte>();
        if (!sheet.TryGetRow(r.AetheryteId, out var row)) { Log.Warn($"cities: aetheryte {r.AetheryteId} not found"); return null; }

        // Prefer the Level row; fall back to the map marker if absent.
        var level = row.Level[0];
        if (level.IsValid)
        {
            var l = level.Value;
            var pos = new Vector3(l.X, l.Y, l.Z);
            Log.Debug($"cities: {r.Name} aetheryte {r.AetheryteId} at {pos}");
            return pos;
        }

        Log.Warn($"cities: no Level for aetheryte {r.AetheryteId}");
        return null;
    }
}
