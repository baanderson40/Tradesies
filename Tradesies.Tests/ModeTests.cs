using System.Collections.Generic;
using System.Linq;
using Tradesies.Logic;
using Xunit;

namespace Tradesies.Tests;

public class ModeTests
{
    static ItemKey K(uint id) => new(id, false);
    static PlanEntry E(uint id, uint target = 0, uint muleKeeps = 0) => new() { ItemId = id, Target = target, MuleKeeps = muleKeeps };

    [Fact]
    public void GiveOnlyGivesSurplusAndNeverAsks()
    {
        var owned = new Dictionary<ItemKey, uint> { [K(5)] = 30, [K(6)] = 1 };
        var (give, ask) = TradePlanner.PlanPar([E(5, 10), E(6, 10)], owned, 0, null, PlanMode.Give);
        Assert.Equal(20u, give.Items[K(5)]);
        Assert.False(give.Items.ContainsKey(K(6)));
        Assert.True(ask.IsEmpty);
    }

    [Fact]
    public void CollectCharacterNeitherGivesNorAsks()
    {
        var (give, ask) = TradePlanner.PlanPar([E(5, 10)], new Dictionary<ItemKey, uint> { [K(5)] = 30 }, 100, null, PlanMode.Collect);
        Assert.True(give.IsEmpty);
        Assert.True(ask.IsEmpty);
    }

    [Fact]
    public void CollectHandsOverStockAboveMuleReserve()
    {
        var owned = new Dictionary<ItemKey, uint> { [K(5)] = 40, [K(6)] = 3, [K(7)] = 99 };
        var w = TradePlanner.PlanCollect([E(5), E(6, 0, 5), E(1, 0, 5_000_000)], owned, 12_000_000);
        Assert.Equal(40u, w.Items[K(5)]);
        Assert.False(w.Items.ContainsKey(K(6)));   // reserve covers it
        Assert.False(w.Items.ContainsKey(K(7)));   // not in the plan
        Assert.Equal(7_000_000u, w.Gil);
    }

    [Fact]
    public void ReserveLimitsWhatMuleGivesInPar()
    {
        var owned = new Dictionary<ItemKey, uint> { [K(5)] = 100 };
        var (o, g) = TradePlanner.AfterReserve([E(5, 0, 80), E(1, 0, 1_000)], owned, 600);
        Assert.Equal(20u, o[K(5)]);
        Assert.Equal(0u, g);
        var ask = new Want { Gil = 500 }; ask.Items[K(5)] = 50;
        var stock = TradePlanner.ClampToStock(ask, o, g);
        Assert.Equal(20u, stock.Items[K(5)]);
        Assert.Equal(0u, stock.Gil);
    }

    [Fact]
    public void LegacyConfigBecomesOneParPlanWithTheOldCharacters()
    {
        var plans = PlanMigration.FromLegacy([E(5, 10)], new ulong[] { 1, 2 });
        Assert.Single(plans);
        Assert.Equal(PlanMode.Par, plans[0].Mode);
        Assert.Equal(new ulong[] { 1, 2 }, plans[0].Cids.ToArray());
    }

    [Fact]
    public void StagesFoldIntoPlansInStageOrder()
    {
        var a = new Plan { Name = "A", Mode = PlanMode.Give, Entries = [E(5)] };
        var b = new Plan { Name = "B", Mode = PlanMode.Par, Entries = [E(6, 1)] };
        var c = new Plan { Name = "Unused" };
        var stages = new[]
        {
            new Stage { Name = "s1", PlanId = a.Id, Cids = [10] },
            new Stage { Name = "s2", PlanId = b.Id, Cids = [20, 30], Enabled = false },
            new Stage { Name = "s3", PlanId = a.Id, Cids = [10] },
        };
        var r = PlanMigration.FromStages([a, b, c], stages);
        Assert.Equal(4, r.Count);
        Assert.Same(a, r[0]);
        Assert.Equal(new ulong[] { 10 }, r[0].Cids.ToArray());
        Assert.Same(b, r[1]);
        Assert.False(r[1].Enabled);
        Assert.Equal("A (s3)", r[2].Name);          // second use of plan A becomes a copy
        Assert.NotEqual(a.Id, r[2].Id);
        Assert.Equal(PlanMode.Give, r[2].Mode);
        Assert.Same(c, r[3]);
    }

    private static PlanEntry Cap(PlanEntry e, uint max) { e.MaxMove = max; return e; }

    [Fact]
    public void GiveLimitCapsWhatIsGiven()
    {
        var owned = new Dictionary<ItemKey, uint> { [K(5)] = 500 };
        var (give, _) = TradePlanner.PlanPar([E(5, 99), Cap(E(1, 0), 6_000_000)], owned, 20_000_000, null, PlanMode.Give);
        Assert.Equal(401u, give.Items[K(5)]);
        Assert.Equal(6_000_000u, give.Gil);
    }

    [Fact]
    public void GiveLimitDoesNotRaiseWhatIsGiven()
    {
        var (give, _) = TradePlanner.PlanPar([Cap(E(1, 0), 6_000_000)], new Dictionary<ItemKey, uint>(), 2_500_000, null, PlanMode.Give);
        Assert.Equal(2_500_000u, give.Gil);
    }

    [Fact]
    public void GiveLimitIgnoredInPar()
    {
        var owned = new Dictionary<ItemKey, uint> { [K(5)] = 100 };
        var (give, _) = TradePlanner.PlanPar([Cap(E(5, 10), 5)], owned, 0);
        Assert.Equal(90u, give.Items[K(5)]);
    }

    [Fact]
    public void CollectLimitCapsWhatIsHandedOver()
    {
        var w = TradePlanner.PlanCollect([Cap(E(1, 0, 1_000_000), 3_000_000), E(5, 0, 5)], new Dictionary<ItemKey, uint> { [K(5)] = 50 }, 12_000_000);
        Assert.Equal(3_000_000u, w.Gil);
        Assert.Equal(45u, w.Items[K(5)]);
    }
}
