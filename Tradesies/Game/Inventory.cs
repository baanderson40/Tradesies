using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using Tradesies.Logic;

namespace Tradesies.Game;

/// <summary>Inventory snapshots. All methods must run on the framework thread.</summary>
public static unsafe class Inventory
{
    public static readonly InventoryType[] Containers =
    [
        InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4,
        InventoryType.Crystals,
    ];

    private static readonly Dictionary<uint, bool> TradableCache = [];

    public static bool IsTradable(uint itemId)
    {
        if (itemId is >= 2 and <= 19) return true; // crystals / shards / clusters
        if (TradableCache.TryGetValue(itemId, out var v)) return v;
        var sheet = Plugin.Data.GetExcelSheet<Item>();
        v = sheet.TryGetRow(itemId, out var row) && !row.IsUntradable;
        TradableCache[itemId] = v;
        return v;
    }

    public static List<InvSlot> TradableSlots()
    {
        var list = new List<InvSlot>();
        var im = InventoryManager.Instance();
        if (im == null) return list;
        foreach (var type in Containers)
        {
            var cont = im->GetInventoryContainer(type);
            if (cont == null || !cont->IsLoaded) continue;
            for (var i = 0; i < cont->Size; i++)
            {
                var item = cont->GetInventorySlot(i);
                if (item == null || item->ItemId == 0 || item->Quantity <= 0) continue;
                if (!IsTradable(item->ItemId)) continue;
                list.Add(new InvSlot((int)type, i, new ItemKey(item->ItemId, item->IsHighQuality()), (uint)item->Quantity));
            }
        }

        return list;
    }

    public static Dictionary<ItemKey, uint> Totals()
    {
        var d = new Dictionary<ItemKey, uint>();
        foreach (var s in TradableSlots())
            d[s.Key] = d.GetValueOrDefault(s.Key) + s.Qty;
        return d;
    }

    /// <summary>Crystal/shard/cluster totals (item ids 2-19); used for the receiver's stack-cap check.</summary>
    public static Dictionary<ItemKey, uint> Crystals()
    {
        var d = new Dictionary<ItemKey, uint>();
        var im = InventoryManager.Instance();
        if (im == null) return d;
        for (uint id = 2; id <= 19; id++)
        {
            var n = im->GetInventoryItemCount(id);
            if (n > 0) d[new ItemKey(id, false)] = (uint)n;
        }

        return d;
    }

    private static readonly Dictionary<uint, uint> StackSizes = [];

    /// <summary>How many of an item fit on one stack (from the item sheet).</summary>
    public static uint StackSize(uint itemId)
    {
        if (StackSizes.TryGetValue(itemId, out var n)) return n;
        n = Plugin.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var row) ? Math.Max(1u, row.StackSize) : 1u;
        StackSizes[itemId] = n;
        return n;
    }

    /// <summary>Free slots in the four main bag pages (minus <paramref name="reserve"/>) and room left in partly filled stacks.</summary>
    public static BagSpace BagSpace(int reserve)
    {
        var space = new BagSpace();
        var im = InventoryManager.Instance();
        if (im == null) return space;
        var free = 0;
        foreach (var type in new[] { InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4 })
        {
            var cont = im->GetInventoryContainer(type);
            if (cont == null || !cont->IsLoaded) continue;
            for (var i = 0; i < cont->Size; i++)
            {
                var item = cont->GetInventorySlot(i);
                if (item == null || item->ItemId == 0 || item->Quantity <= 0) { free++; continue; }
                var stack = StackSize(item->ItemId);
                if (stack > 1 && item->Quantity < stack)
                {
                    var key = new ItemKey(item->ItemId, item->IsHighQuality());
                    space.Room[key] = space.Room.GetValueOrDefault(key) + (stack - (uint)item->Quantity);
                }
            }
        }

        space.FreeSlots = Math.Max(0, free - Math.Max(0, reserve));
        return space;
    }

    public static uint Gil()
    {
        var im = InventoryManager.Instance();
        return im == null ? 0 : (uint)Math.Max(0, im->GetInventoryItemCount(1));
    }

    public static string ItemName(uint id)
        => Plugin.Data.GetExcelSheet<Item>().TryGetRow(id, out var r) ? r.Name.ExtractText() : $"#{id}";

    public static string Describe(Dictionary<ItemKey, uint> items) =>
        string.Join(", ", items.Select(kv => $"{ItemName(kv.Key.Id)}{(kv.Key.Hq ? " HQ" : "")} x{kv.Value}"));

    public static int HandInFilled()
    {
        var im = InventoryManager.Instance();
        var cont = im->GetInventoryContainer(InventoryType.HandIn);
        if (cont == null) return 0;
        var n = 0;
        for (var i = 0; i < Math.Min(5, (int)cont->Size); i++)
            if (cont->GetInventorySlot(i)->ItemId != 0) n++;
        return n;
    }
}
