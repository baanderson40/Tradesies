using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;

namespace Tradesies.Logic;

/// <summary>Who travels to whom when meeting.</summary>
public enum MeetingMode
{
    /// <summary>Alts visit the mule's world (they return home afterwards).</summary>
    AltsVisitMule,

    /// <summary>The mule visits each alt's world; alts stay on their home worlds.</summary>
    MuleVisitsAlts,
}

public readonly record struct ItemKey(uint Id, bool Hq)
{
    public override string ToString() => $"{Id}{(Hq ? "HQ" : "")}";
}

/// <summary>
/// One line of the PAR plan: every character should end up holding exactly <see cref="Target"/> of the item.
/// ItemId 1 is gil.
/// </summary>
public sealed class PlanEntry
{
    public const uint GilId = 1;

    public uint ItemId { get; set; }
    public bool Hq { get; set; }
    /// <summary>PAR/Give: how many the character keeps. Unused in Collect.</summary>
    public uint Target { get; set; }

    /// <summary>PAR/Collect: how many the mule keeps for itself (never given away). Gil too.</summary>
    [JsonProperty("BossKeeps")] // saved configs still use the old name
    public uint MuleKeeps { get; set; }

    /// <summary>Give/Collect: the most to move in total (0 = no limit). Applied after the keep amounts.</summary>
    public uint MaxMove { get; set; }

    public bool Enabled { get; set; } = true;

    public bool IsGil => ItemId == GilId;
    public ItemKey Key => new(ItemId, Hq);
}

/// <summary>A physical inventory stack.</summary>
public readonly record struct InvSlot(int Container, int Slot, ItemKey Key, uint Qty);

/// <summary>An item stack (or part of it) offered in a trade.</summary>
public readonly record struct Offer(int Container, int Slot, ItemKey Key, uint Qty);

public sealed class TradeRound
{
    public List<Offer> Items { get; } = [];
    public uint Gil { get; set; }
    public bool IsEmpty => Items.Count == 0 && Gil == 0;

    public override string ToString() =>
        $"Round[{string.Join(", ", Items.Select(o => $"{o.Key}x{o.Qty}@{o.Container}:{o.Slot}"))}; gil={Gil}]";
}

/// <summary>What the giver still has to hand over.</summary>
public sealed class Want
{
    public Dictionary<ItemKey, uint> Items { get; } = [];
    public uint Gil { get; set; }
    public bool IsEmpty => Gil == 0 && Items.Values.All(v => v == 0);

    public override string ToString() =>
        $"Want[{string.Join(", ", Items.Select(kv => $"{kv.Key}x{kv.Value}"))}; gil={Gil}]";

    public Want Clone()
    {
        var w = new Want { Gil = Gil };
        foreach (var kv in Items) w.Items[kv.Key] = kv.Value;
        return w;
    }

    /// <summary>Subtract what was actually transferred; never goes below zero.</summary>
    public void Subtract(IReadOnlyDictionary<ItemKey, uint> sentItems, uint sentGil)
    {
        foreach (var (key, qty) in sentItems)
        {
            if (!Items.TryGetValue(key, out var left)) continue;
            Items[key] = qty >= left ? 0 : left - qty;
        }

        Gil = sentGil >= Gil ? 0 : Gil - sentGil;
        foreach (var k in Items.Where(kv => kv.Value == 0).Select(kv => kv.Key).ToList())
            Items.Remove(k);
    }
}

public static class TradePlanner
{
    public const int MaxSlots = 5;
    public const uint MaxGil = 1_000_000;

    /// <summary>
    /// PAR planning from one character's point of view: above target = surplus to give,
    /// below target = shortfall to ask for. Gil is entry id 1.
    /// </summary>
    public static (Want Give, Want Ask) PlanPar(IEnumerable<PlanEntry> entries, IReadOnlyDictionary<ItemKey, uint> owned,
                                                uint ownedGil, Action<string>? log = null, PlanMode mode = PlanMode.Par)
    {
        var give = new Want();
        var ask = new Want();
        if (mode == PlanMode.Collect) { log?.Invoke("PlanPar: collect mode, character neither gives nor asks"); return (give, ask); }
        var seen = new HashSet<ItemKey>();
        foreach (var e in entries)
        {
            if (!e.Enabled || e.ItemId == 0) continue;
            if (!seen.Add(e.Key)) { log?.Invoke($"PlanPar: duplicate entry for {e.Key} ignored"); continue; }

            var have = e.IsGil ? ownedGil : owned.GetValueOrDefault(e.Key);
            if (have > e.Target)
            {
                var d = have - e.Target;
                if (mode == PlanMode.Give && e.MaxMove > 0) d = Math.Min(d, e.MaxMove);
                if (e.IsGil) give.Gil = d; else give.Items[e.Key] = d;
            }
            else if (have < e.Target && mode == PlanMode.Par)
            {
                var d = e.Target - have;
                if (e.IsGil) ask.Gil = d; else ask.Items[e.Key] = d;
            }
        }

        log?.Invoke($"PlanPar -> give {give}, ask {ask}");
        return (give, ask);
    }

    /// <summary>Collect: what the mule hands over, i.e. its stock above the per-entry "mule keeps" reserve.</summary>
    public static Want PlanCollect(IEnumerable<PlanEntry> entries, IReadOnlyDictionary<ItemKey, uint> owned, uint ownedGil, Action<string>? log = null)
    {
        var want = new Want();
        var seen = new HashSet<ItemKey>();
        foreach (var e in entries)
        {
            if (!e.Enabled || e.ItemId == 0 || !seen.Add(e.Key)) continue;
            var have = e.IsGil ? ownedGil : owned.GetValueOrDefault(e.Key);
            if (have <= e.MuleKeeps) continue;
            var d = have - e.MuleKeeps;
            if (e.MaxMove > 0) d = Math.Min(d, e.MaxMove);
            if (e.IsGil) want.Gil = d; else want.Items[e.Key] = d;
        }

        log?.Invoke($"PlanCollect -> {want}");
        return want;
    }

    /// <summary>The mule's stock with each entry's "mule keeps" reserve taken out (never goes below zero).</summary>
    public static (Dictionary<ItemKey, uint> Owned, uint Gil) AfterReserve(IEnumerable<PlanEntry> entries, IReadOnlyDictionary<ItemKey, uint> owned, uint ownedGil)
    {
        var o = owned.ToDictionary(kv => kv.Key, kv => kv.Value);
        var gil = ownedGil;
        foreach (var e in entries.Where(x => x.Enabled && x.ItemId != 0))
        {
            if (e.IsGil) gil = gil > e.MuleKeeps ? gil - e.MuleKeeps : 0;
            else if (o.TryGetValue(e.Key, out var v)) o[e.Key] = v > e.MuleKeeps ? v - e.MuleKeeps : 0;
        }

        return (o, gil);
    }

    /// <summary>Limit a want to what the giver actually owns.</summary>
    public static Want ClampToStock(Want want, IReadOnlyDictionary<ItemKey, uint> owned, uint ownedGil)
    {
        var w = new Want { Gil = Math.Min(want.Gil, ownedGil) };
        foreach (var (k, v) in want.Items)
        {
            var n = Math.Min(v, owned.GetValueOrDefault(k));
            if (n > 0) w.Items[k] = n;
        }

        return w;
    }

    public const uint CrystalStackCap = 9999;
    public const uint GilCap = 999_999_999;

    /// <summary>
    /// Limit a want to what the receiver can hold: crystals (ids 2-19, NQ) cap at 9,999 and gil at 999,999,999.
    /// Returns a new Want; the input is untouched.
    /// </summary>
    public static Want ClampToReceiver(Want want, IReadOnlyDictionary<ItemKey, uint> receiverCrystals, uint receiverGil, Action<string>? log = null)
    {
        var w = want.Clone();
        foreach (var key in w.Items.Keys.ToList())
        {
            if (key.Hq || key.Id is < 2 or > 19) continue;
            var space = CrystalStackCap - Math.Min(CrystalStackCap, receiverCrystals.GetValueOrDefault(key));
            var clamped = Math.Min(w.Items[key], space);
            if (clamped != w.Items[key]) log?.Invoke($"ClampToReceiver: {key} {w.Items[key]} -> {clamped} (receiver has {receiverCrystals.GetValueOrDefault(key)})");
            if (clamped == 0) w.Items.Remove(key); else w.Items[key] = clamped;
        }

        var gilSpace = GilCap - Math.Min(GilCap, receiverGil);
        if (w.Gil > gilSpace)
        {
            log?.Invoke($"ClampToReceiver: gil {w.Gil} -> {gilSpace}");
            w.Gil = gilSpace;
        }

        return w;
    }

    /// <summary>
    /// Limit a want to what the receiver's bags can hold: room left in partial stacks first, then free slots times the
    /// item's stack size. Crystals (own container) and gil are not touched. Free slots are shared between the items in
    /// plan order. Returns a new Want; the input is untouched.
    /// </summary>
    public static Want ClampToBags(Want want, BagSpace space, Func<uint, uint> stackSize, Action<string>? log = null)
    {
        var w = want.Clone();
        var bag = space.Clone();
        foreach (var key in w.Items.Keys.ToList())
        {
            if (!key.Hq && key.Id is >= 2 and <= 19) continue; // crystals have their own cap
            var take = bag.Take(key, w.Items[key], Math.Max(1u, stackSize(key.Id)));
            if (take != w.Items[key]) log?.Invoke($"ClampToBags: {key} {w.Items[key]} -> {take} (receiver has {space.FreeSlots} free slots)");
            if (take == 0) w.Items.Remove(key); else w.Items[key] = take;
        }

        return w;
    }

    /// <summary>Plan one trade window worth of offers: up to 5 stacks and up to 1,000,000 gil.</summary>
    public static TradeRound PlanRound(Want want, uint haveGil, IEnumerable<InvSlot> slots, Action<string>? log = null)
    {
        var round = new TradeRound();
        var slotList = slots.ToList();
        var used = new HashSet<(int, int)>();

        foreach (var (key, need) in want.Items)
        {
            var left = need;
            foreach (var s in slotList.Where(s => s.Key == key && s.Qty > 0))
            {
                if (left == 0 || round.Items.Count >= MaxSlots) break;
                if (!used.Add((s.Container, s.Slot))) continue;
                var q = Math.Min(left, s.Qty);
                round.Items.Add(new Offer(s.Container, s.Slot, key, q));
                left -= q;
            }

            if (round.Items.Count >= MaxSlots) break;
        }

        round.Gil = Math.Min(Math.Min(want.Gil, haveGil), MaxGil);
        log?.Invoke($"PlanRound({want}, haveGil={haveGil}) -> {round}");
        return round;
    }
}

/// <summary>What a character's main bags can still take: free slots (after the reserve) and room left in partial stacks.</summary>
public sealed class BagSpace
{
    public int FreeSlots { get; set; }
    public Dictionary<ItemKey, uint> Room { get; set; } = [];

    public BagSpace Clone() => new() { FreeSlots = FreeSlots, Room = new Dictionary<ItemKey, uint>(Room) };

    /// <summary>Reserve and use up space for up to <paramref name="qty"/> items; returns how many fit.</summary>
    public uint Take(ItemKey key, uint qty, uint stack)
    {
        var room = Room.GetValueOrDefault(key);
        var capacity = (ulong)room + (ulong)Math.Max(0, FreeSlots) * stack;
        var take = (uint)Math.Min((ulong)qty, capacity);
        var fromRoom = Math.Min(take, room);
        var rest = take - fromRoom;
        Room[key] = room - fromRoom;
        FreeSlots -= (int)((rest + stack - 1) / stack);
        // the last new stack may be only partly filled: that leftover is room for the next call
        var leftover = (uint)((ulong)((rest + stack - 1) / stack) * stack - rest);
        if (leftover > 0) Room[key] = Room[key] + leftover;
        return take;
    }

    /// <summary>Record that this much of an item was handed over (crystals are ignored).</summary>
    public void Received(ItemKey key, uint qty, uint stack)
    {
        if (!key.Hq && key.Id is >= 2 and <= 19) return;
        Take(key, qty, Math.Max(1u, stack));
    }
}
