using System;
using System.Collections.Generic;
using System.Linq;

namespace Tradesies.Logic;

/// <summary>Compares what one side counted in its bags with what the other side says it sent.</summary>
public static class RoundCheck
{
    /// <summary>Null when both agree, otherwise a short description of the difference.</summary>
    public static string? Mismatch(IReadOnlyDictionary<ItemKey, uint> got, uint gotGil, IReadOnlyDictionary<ItemKey, uint> partnerSent, uint partnerSentGil, Func<ItemKey, string> name)
    {
        var diffs = new List<string>();
        foreach (var k in got.Keys.Union(partnerSent.Keys).OrderBy(k => k.Id).ThenBy(k => k.Hq))
        {
            var a = got.GetValueOrDefault(k);
            var b = partnerSent.GetValueOrDefault(k);
            if (a != b) diffs.Add($"{name(k)}: counted {a:N0}, partner sent {b:N0}");
        }

        if (gotGil != partnerSentGil) diffs.Add($"gil: counted {gotGil:N0}, partner sent {partnerSentGil:N0}");
        return diffs.Count == 0 ? null : string.Join("; ", diffs);
    }
}
