using System.Collections.Generic;
using System.Linq;
using Tradesies.Logic;
using Xunit;

namespace Tradesies.Tests;

public class PlannerTests
{
    static ItemKey K(uint id, bool hq = false) => new(id, hq);

    static PlanEntry E(uint id, uint target, bool hq = false, bool enabled = true) =>
        new() { ItemId = id, Hq = hq, Target = target, Enabled = enabled };

    [Fact]
    public void Par_SurplusGoesToGive_ShortfallToAsk()
    {
        var owned = new Dictionary<ItemKey, uint> { [K(5)] = 120, [K(6)] = 3 };
        var (give, ask) = TradePlanner.PlanPar([E(5, 100), E(6, 10), E(7, 4)], owned, 0);
        Assert.Equal(20u, give.Items[K(5)]);
        Assert.Equal(7u, ask.Items[K(6)]);
        Assert.Equal(4u, ask.Items[K(7)]);
        Assert.Single(give.Items);
    }

    [Fact]
    public void Par_ExactlyAtTarget_DoesNothing()
    {
        var owned = new Dictionary<ItemKey, uint> { [K(5)] = 100 };
        var (give, ask) = TradePlanner.PlanPar([E(5, 100)], owned, 0);
        Assert.True(give.IsEmpty);
        Assert.True(ask.IsEmpty);
    }

    [Fact]
    public void Par_Gil_IsEntryOne()
    {
        var (give, ask) = TradePlanner.PlanPar([E(1, 50_000)], new Dictionary<ItemKey, uint>(), 80_000);
        Assert.Equal(30_000u, give.Gil);
        Assert.True(ask.IsEmpty);

        var (give2, ask2) = TradePlanner.PlanPar([E(1, 50_000)], new Dictionary<ItemKey, uint>(), 20_000);
        Assert.True(give2.IsEmpty);
        Assert.Equal(30_000u, ask2.Gil);
    }

    [Fact]
    public void Par_DisabledAndDuplicateEntriesIgnored()
    {
        var owned = new Dictionary<ItemKey, uint> { [K(5)] = 1 };
        var (_, ask) = TradePlanner.PlanPar([E(5, 10, enabled: false), E(6, 2), E(6, 99)], owned, 0);
        Assert.False(ask.Items.ContainsKey(K(5)));
        Assert.Equal(2u, ask.Items[K(6)]);
    }

    [Fact]
    public void Par_HqAndNqAreSeparate()
    {
        var owned = new Dictionary<ItemKey, uint> { [K(5)] = 10 };
        var (give, ask) = TradePlanner.PlanPar([E(5, 4, hq: true)], owned, 0);
        Assert.True(give.IsEmpty);
        Assert.Equal(4u, ask.Items[K(5, true)]);
    }

    [Fact]
    public void ClampToStock_LimitsToWhatMuleOwns()
    {
        var ask = new Want { Gil = 500 };
        ask.Items[K(5)] = 10;
        ask.Items[K(6)] = 5;
        var c = TradePlanner.ClampToStock(ask, new Dictionary<ItemKey, uint> { [K(5)] = 3 }, 200);
        Assert.Equal(3u, c.Items[K(5)]);
        Assert.False(c.Items.ContainsKey(K(6)));
        Assert.Equal(200u, c.Gil);
    }

    [Fact]
    public void PlanRound_SplitsAcrossStacks()
    {
        var want = new Want();
        want.Items[K(5)] = 150;
        var slots = new[] { new InvSlot(0, 0, K(5), 99), new InvSlot(0, 3, K(5), 99) };
        var r = TradePlanner.PlanRound(want, 0, slots);
        Assert.Equal(2, r.Items.Count);
        Assert.Equal(99u, r.Items[0].Qty);
        Assert.Equal(51u, r.Items[1].Qty);
    }

    [Fact]
    public void PlanRound_CapsAtFiveSlots_ThenContinuesNextRound()
    {
        var want = new Want();
        want.Items[K(5)] = 700;
        var slots = Enumerable.Range(0, 7).Select(i => new InvSlot(0, i, K(5), 100)).ToList();
        var r1 = TradePlanner.PlanRound(want, 0, slots);
        Assert.Equal(5, r1.Items.Count);

        want.Subtract(r1.Items.GroupBy(o => o.Key).ToDictionary(g => g.Key, g => (uint)g.Sum(o => o.Qty)), 0);
        Assert.Equal(200u, want.Items[K(5)]);

        var r2 = TradePlanner.PlanRound(want, 0, slots.Skip(5));
        Assert.Equal(2, r2.Items.Count);
    }

    [Fact]
    public void PlanRound_GilCappedAtOneMillion()
    {
        var want = new Want { Gil = 2_500_000 };
        var r = TradePlanner.PlanRound(want, 3_000_000, []);
        Assert.Equal(1_000_000u, r.Gil);
        Assert.False(r.IsEmpty);
    }

    [Fact]
    public void PlanRound_GilCappedAtHave()
    {
        var want = new Want { Gil = 500 };
        Assert.Equal(200u, TradePlanner.PlanRound(want, 200, []).Gil);
    }

    [Fact]
    public void PlanRound_NothingAvailable_IsEmpty()
    {
        var want = new Want();
        want.Items[K(9)] = 5;
        Assert.True(TradePlanner.PlanRound(want, 0, [new InvSlot(0, 0, K(5), 10)]).IsEmpty);
    }

    [Fact]
    public void Subtract_NeverGoesNegative_AndRemovesFinished()
    {
        var want = new Want { Gil = 100 };
        want.Items[K(5)] = 10;
        want.Subtract(new Dictionary<ItemKey, uint> { [K(5)] = 50 }, 500);
        Assert.True(want.IsEmpty);
        Assert.Empty(want.Items);
    }
}

public class StatsAndClampTests
{
    static ItemKey K(uint id, bool hq = false) => new(id, hq);

    [Fact]
    public void Clamp_CrystalsCappedAtStackLimit()
    {
        var want = new Want();
        want.Items[K(5)] = 5000;
        var clamped = TradePlanner.ClampToReceiver(want, new Dictionary<ItemKey, uint> { [K(5)] = 8000 }, 0);
        Assert.Equal(1999u, clamped.Items[K(5)]);
        Assert.Equal(5000u, want.Items[K(5)]); // input untouched
    }

    [Fact]
    public void Clamp_FullReceiverDropsCrystalEntry()
    {
        var want = new Want();
        want.Items[K(5)] = 100;
        var clamped = TradePlanner.ClampToReceiver(want, new Dictionary<ItemKey, uint> { [K(5)] = 9999 }, 0);
        Assert.Empty(clamped.Items);
    }

    [Fact]
    public void Clamp_NonCrystalItemsUntouched_GilCapped()
    {
        var want = new Want { Gil = 500_000_000 };
        want.Items[K(30000)] = 7;
        var clamped = TradePlanner.ClampToReceiver(want, new Dictionary<ItemKey, uint>(), 900_000_000);
        Assert.Equal(7u, clamped.Items[K(30000)]);
        Assert.Equal(99_999_999u, clamped.Gil);
    }

    [Fact]
    public void Stats_AccumulatesPerCharacterAndTotal()
    {
        var st = new SessionStats();
        st.Add("A", new Dictionary<ItemKey, uint> { [K(5)] = 10 }, 100);
        st.Add("A", new Dictionary<ItemKey, uint> { [K(5)] = 5 }, 50);
        st.Add("B", new Dictionary<ItemKey, uint> { [K(6)] = 1 }, 0);
        st.Skip("C", "timeout");
        Assert.Equal(2, st.CharactersTraded);
        Assert.Equal(150u, st.TotalGil);
        Assert.Equal(15u, st.TotalItems()[K(5)]);
        var text = st.Summarize(id => $"item{id}");
        Assert.Contains("A: gave item5 x15, 150 gil", text);
        Assert.Contains("skipped C: timeout", text);
    }

    [Fact]
    public void Stats_SplitsGaveAndReceivedPerCharacter()
    {
        var st = new SessionStats();
        st.Add("A (W1)", new Dictionary<ItemKey, uint> { [K(5)] = 10 }, 100, Flow.Gave);
        st.Add("A (W1)", new Dictionary<ItemKey, uint> { [K(6)] = 3 }, 7, Flow.Received);
        st.Add("A (W2)", new Dictionary<ItemKey, uint>(), 5, Flow.Received);
        var text = st.Summarize(id => $"item{id}");
        Assert.Equal(2, st.CharactersTraded); // same name on two worlds counts twice
        Assert.Contains("A (W1): gave item5 x10, 100 gil; received item6 x3, 7 gil", text);
        Assert.Contains("A (W2): received 5 gil", text);
        Assert.Contains("Total: gave item5 x10, 100 gil; received item6 x3, 12 gil", text);
    }

    [Fact]
    public void Bags_RoomInPartialStackPlusFreeSlots()
    {
        var want = new Want();
        want.Items[K(30000)] = 5000;
        var space = new BagSpace { FreeSlots = 2, Room = new Dictionary<ItemKey, uint> { [K(30000)] = 100 } };
        var clamped = TradePlanner.ClampToBags(want, space, _ => 999);
        Assert.Equal(100u + 2 * 999u, clamped.Items[K(30000)]);
        Assert.Equal(5000u, want.Items[K(30000)]); // input untouched
        Assert.Equal(2, space.FreeSlots);          // input untouched
    }

    [Fact]
    public void Bags_FullReceiverDropsItem()
    {
        var want = new Want();
        want.Items[K(30000)] = 10;
        var clamped = TradePlanner.ClampToBags(want, new BagSpace { FreeSlots = 0 }, _ => 999);
        Assert.Empty(clamped.Items);
    }

    [Fact]
    public void Bags_FreeSlotsAreSharedBetweenItems()
    {
        var want = new Want();
        want.Items[K(30000)] = 1500;
        want.Items[K(30001)] = 1500;
        var clamped = TradePlanner.ClampToBags(want, new BagSpace { FreeSlots = 3 }, _ => 999);
        Assert.Equal(1500u, clamped.Items[K(30000)]); // 2 slots
        Assert.Equal(999u, clamped.Items[K(30001)]);  // the last slot
    }

    [Fact]
    public void Bags_CrystalsAndGilIgnored()
    {
        var want = new Want { Gil = 5 };
        want.Items[K(5)] = 9000;
        var clamped = TradePlanner.ClampToBags(want, new BagSpace { FreeSlots = 0 }, _ => 999);
        Assert.Equal(9000u, clamped.Items[K(5)]);
        Assert.Equal(5u, clamped.Gil);
    }

    [Fact]
    public void Bags_ReceivedUpdatesSpace()
    {
        var space = new BagSpace { FreeSlots = 2 };
        space.Received(K(30000), 1000, 999); // two slots: 999 + 1, leaving 998 of room
        Assert.Equal(0, space.FreeSlots);
        Assert.Equal(998u, space.Room[K(30000)]);
    }
}

public class ShortfallTrackerTests
{
    static ItemKey K(uint id) => new(id, false);

    static Want W(uint id, uint n) { var w = new Want(); w.Items[K(id)] = n; return w; }

    [Fact]
    public void Revisitable_OnlyWhenMuleHasStockForShortfall()
    {
        var t = new ShortfallTracker();
        t.Record(1, "A", W(5, 10));
        t.Record(2, "B", W(6, 10));
        var r = t.Revisitable(new Dictionary<ItemKey, uint> { [K(5)] = 2 }, 0);
        Assert.Single(r);
        Assert.Equal("A", r[0].Name);
    }

    [Fact]
    public void Record_EmptyWantClearsCharacter()
    {
        var t = new ShortfallTracker();
        t.Record(1, "A", W(5, 10));
        t.Record(1, "A", new Want());
        Assert.Equal(0, t.Count);
        t.Record(2, "B", W(5, 1));
        t.Clear(2);
        Assert.Equal(0, t.Count);
    }

    [Theory]
    [InlineData(1, 3, 5, 2, true)]    // moved items, characters fillable
    [InlineData(1, 3, 0, 2, false)]   // unproductive pass
    [InlineData(3, 3, 5, 2, false)]   // pass limit reached
    [InlineData(1, 3, 5, 0, false)]   // nobody fillable
    public void ShouldRevisit_Rules(int done, int max, int moves, int fillable, bool expected)
        => Assert.Equal(expected, ShortfallTracker.ShouldRevisit(done, max, moves, fillable));
}

/// <summary>Simulates the mule/alt PAR flow with the pure logic (no game): pools, revisits, stop rules.</summary>
public class PassSimulationTests
{
    static ItemKey Item => new(5, false);

    sealed class Sim(uint mule, params (string Name, ulong Cid, uint Have)[] alts)
    {
        public uint Mule = mule;
        public Dictionary<ulong, uint> Have = alts.ToDictionary(a => a.Cid, a => a.Have);
        public Dictionary<ulong, string> Names = alts.ToDictionary(a => a.Cid, a => a.Name);
        public List<string> Visits = [];
        public SessionStats Stats = new();
        public ShortfallTracker Tracker = new();

        public void Visit(ulong cid, uint target)
        {
            Visits.Add(Names[cid]);
            var entry = new PlanEntry { ItemId = 5, Target = target };
            var owned = new Dictionary<ItemKey, uint> { [Item] = Have[cid] };
            var (give, ask) = TradePlanner.PlanPar([entry], owned, 0);

            // Phase A: surplus to mule
            if (give.Items.TryGetValue(Item, out var surplus))
            {
                Have[cid] -= surplus; Mule += surplus;
                Stats.Add(Names[cid], new Dictionary<ItemKey, uint> { [Item] = surplus }, 0);
            }

            // Phase B: shortfall from mule
            var stock = TradePlanner.ClampToStock(ask, new Dictionary<ItemKey, uint> { [Item] = Mule }, 0);
            var remaining = ask.Clone();
            if (stock.Items.TryGetValue(Item, out var give2))
            {
                Mule -= give2; Have[cid] += give2;
                remaining.Subtract(new Dictionary<ItemKey, uint> { [Item] = give2 }, 0);
                Stats.Add(Names[cid], new Dictionary<ItemKey, uint> { [Item] = give2 }, 0);
            }

            Tracker.Record(cid, Names[cid], remaining);
        }

        public void RunPasses(uint target, int maxPasses)
        {
            var queue = Have.Keys.ToList();
            for (var pass = 1; ; pass++)
            {
                var start = Stats.Moves;
                foreach (var cid in queue) Visit(cid, target);
                var fillable = Tracker.Revisitable(new Dictionary<ItemKey, uint> { [Item] = Mule }, 0);
                if (!ShortfallTracker.ShouldRevisit(pass, maxPasses, Stats.Moves - start, fillable.Count)) break;
                queue = fillable.Select(f => f.Cid).ToList();
            }
        }
    }

    [Fact]
    public void ShortCharacterIsRevisitedAfterLaterSurplusArrives_SatisfiedOneIsNot()
    {
        // target 100. A is short 50 (mule empty at first), B has +60 surplus, C is exactly on target.
        var sim = new Sim(0, ("A", 1, 50), ("B", 2, 160), ("C", 3, 100));
        sim.RunPasses(100, 3);

        Assert.Equal(["A", "B", "C", "A"], sim.Visits);   // A visited again, C never
        Assert.Equal(100u, sim.Have[3]);
        Assert.Equal(100u, sim.Have[2]);
        Assert.Equal(100u, sim.Have[1]);                  // A needed 50, the mule got 60 from B
        Assert.Equal(10u, sim.Mule);
    }

    [Fact]
    public void NobodyFillable_StopsAfterFirstPass()
    {
        var sim = new Sim(0, ("A", 1, 10), ("B", 2, 10));
        sim.RunPasses(100, 3);
        Assert.Equal(["A", "B"], sim.Visits);
    }

    [Fact]
    public void PassLimitStopsRevisits()
    {
        var sim = new Sim(0, ("A", 1, 0), ("B", 2, 130), ("C", 3, 0));
        sim.RunPasses(100, 1);
        Assert.Equal(3, sim.Visits.Count);
        Assert.Equal(2, sim.Tracker.Count);               // A and C were left short, but the pass limit stopped revisits
    }
}

public class SummaryTests
{
    private static ItemKey K(uint id, bool hq = false) => new(id, hq);

    [Theory]
    [InlineData(0u, "0")]
    [InlineData(950u, "950")]
    [InlineData(9_999u, "9,999")]
    [InlineData(12_500u, "12.5k")]
    [InlineData(173_720u, "173.7k")]
    [InlineData(1_000_000u, "1M")]
    [InlineData(2_401_322u, "2.4M")]
    public void Compact_ShortensLargeNumbers(uint v, string expected) => Assert.Equal(expected, SummaryText.Compact(v));

    [Fact]
    public void Brief_CountsItemTypesAndGil()
    {
        var a = new SummaryAmounts([new(K(1), 4), new(K(2), 9)], 2_401_322);
        Assert.Equal("2 items, 2.4M gil", SummaryText.Brief(a));
        Assert.Equal("1 item", SummaryText.Brief(new SummaryAmounts([new(K(1), 4)], 0)));
        Assert.Equal("nothing", SummaryText.Brief(SummaryAmounts.Empty));
    }

    [Fact]
    public void SplitLabel_SeparatesTheWorld()
    {
        Assert.Equal(("Syn Vanos'", "Gilgamesh"), SummaryText.SplitLabel("Syn Vanos' (Gilgamesh)"));
        Assert.Equal(("(mule)", ""), SummaryText.SplitLabel("(mule)"));
        Assert.Equal(("Plain", ""), SummaryText.SplitLabel("Plain"));
    }

    [Fact]
    public void Titler_ShowsOnlyTheWorldWhenAllShareAName()
    {
        var t = SummaryText.Titler(["Syn Vanos' (Gilgamesh)", "Syn Vanos' (Cactuar)"]);
        Assert.Equal("Gilgamesh", t("Syn Vanos' (Gilgamesh)"));
        var t2 = SummaryText.Titler(["Alice (Gilgamesh)", "Bob (Cactuar)"]);
        Assert.Equal("Alice (Gilgamesh)", t2("Alice (Gilgamesh)"));
        var t3 = SummaryText.Titler(["Solo (Gilgamesh)"]);
        Assert.Equal("Solo (Gilgamesh)", t3("Solo (Gilgamesh)"));
    }

    [Fact]
    public void Snapshot_SplitsGaveAndReceivedAndTotals()
    {
        var st = new SessionStats();
        st.Add("Syn (W1)", new Dictionary<ItemKey, uint> { [K(5)] = 10 }, 100, Flow.Gave);
        st.Add("Syn (W1)", new Dictionary<ItemKey, uint> { [K(6)] = 3 }, 7, Flow.Received);
        st.Add("Syn (W2)", new Dictionary<ItemKey, uint>(), 5, Flow.Received);
        st.Skip("Syn (W3)", "lock in");
        st.Note("(mule)", "could not return");
        var d = st.Snapshot();
        Assert.Equal(2, d.Traded);
        Assert.Equal(["W1", "W2"], d.Rows.Select(r => r.Title).ToArray());
        Assert.Equal("Syn (W1)", d.Rows[0].Label);
        Assert.Equal(100u, d.Rows[0].Gave.Gil);
        Assert.Single(d.Rows[0].Received.Items);
        Assert.False(d.Rows[1].Gave.Any);
        Assert.Equal(12u, d.TotalReceived.Gil);
        Assert.Equal("W3", d.Skipped[0].Title);
        Assert.Equal("(mule)", d.Notes[0].Title);
        Assert.Equal("lock in", d.Skipped[0].Text);
    }
}
