using System;
using System.Collections.Generic;
using System.Linq;
using Lumina.Excel.Sheets;

namespace Tradesies.Game;

/// <summary>Name search over tradable items (built lazily on first use).</summary>
public static class ItemSearch
{
    private static List<(uint Id, string Name, string Lower)>? items;

    private static List<(uint Id, string Name, string Lower)> Items()
    {
        if (items != null) return items;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        items = Plugin.Data.GetExcelSheet<Item>()
            .Where(i => i.RowId > 0 && !i.IsUntradable)
            .Select(i => (i.RowId, Name: i.Name.ExtractText()))
            .Where(i => i.Name.Length > 0)
            .Select(i => (i.RowId, i.Name, i.Name.ToLowerInvariant()))
            .ToList();
        Log.Debug($"itemsearch: indexed {items.Count} tradable items in {sw.ElapsedMilliseconds}ms");
        return items;
    }

    public static List<(uint Id, string Name)> Find(string query, int max = 40)
    {
        var q = query.Trim().ToLowerInvariant();
        if (q.Length < 2) return [];
        return Items().Where(i => i.Lower.Contains(q)).Take(max).Select(i => (i.Id, i.Name)).ToList();
    }
}
