using System;
using System.Collections.Generic;
using System.Linq;

namespace Tradesies.Logic;

/// <summary>
/// Remembers which characters were left short after their visit, so they can be revisited
/// once the mule has more stock. Characters that met their goals are never revisited.
/// </summary>
public sealed class ShortfallTracker
{
    public sealed record Entry(ulong Cid, string Name, Want Remaining);

    private readonly Dictionary<ulong, Entry> entries = [];

    public int Count => entries.Count;

    /// <summary>Record what a character still lacks. An empty want clears the character.</summary>
    public void Record(ulong cid, string name, Want remaining)
    {
        if (remaining.IsEmpty) entries.Remove(cid);
        else entries[cid] = new Entry(cid, name, remaining.Clone());
    }

    public void Clear(ulong cid) => entries.Remove(cid);

    public void Reset() => entries.Clear();

    /// <summary>Characters whose shortfall the mule could now at least partly cover.</summary>
    public List<Entry> Revisitable(IReadOnlyDictionary<ItemKey, uint> muleOwned, uint muleGil)
        => entries.Values.Where(e => !TradePlanner.ClampToStock(e.Remaining, muleOwned, muleGil).IsEmpty).ToList();

    /// <summary>Decide whether another pass is worthwhile.</summary>
    public static bool ShouldRevisit(int passesDone, int maxPasses, int movesThisPass, int revisitable)
        => revisitable > 0 && passesDone < maxPasses && movesThisPass > 0;
}
