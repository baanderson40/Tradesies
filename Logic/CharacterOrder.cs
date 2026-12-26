using System;
using System.Collections.Generic;
using System.Linq;

namespace Tradesies.Logic;

public static class CharacterOrder
{
    /// <summary>The home world of the character queued after <paramref name="afterCid"/>, or null if it is the last (or unknown).</summary>
    public static string? NextWorld(IReadOnlyList<ulong> cids, IReadOnlyList<string> worlds, ulong afterCid)
    {
        for (var i = 0; i < cids.Count - 1 && i + 1 < worlds.Count; i++)
            if (cids[i] == afterCid) return worlds[i + 1];
        return null;
    }

    /// <summary>
    /// Order characters so the mule makes as few world changes as possible when it visits them:
    /// the mule's own data center first, and inside each data center the mule's current world first,
    /// then the rest grouped by world. The original order is kept within a world.
    /// </summary>
    public static List<T> ForMuleVisits<T>(IEnumerable<T> items, Func<T, string> worldOf, Func<string, string> dcOf,
                                           string muleDc, string muleWorld)
        => items.OrderBy(i => dcOf(worldOf(i)) == muleDc ? 0 : 1)
                .ThenBy(i => dcOf(worldOf(i)), StringComparer.Ordinal)
                .ThenBy(i => worldOf(i) == muleWorld ? 0 : 1)
                .ThenBy(i => worldOf(i), StringComparer.Ordinal)
                .ToList();
}
