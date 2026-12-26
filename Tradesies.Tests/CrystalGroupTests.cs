using System.Linq;
using Tradesies.Logic;
using Xunit;

namespace Tradesies.Tests;

public class CrystalGroupTests
{
    [Fact]
    public void AllExpandsToEighteenItemsWithSameNumbers()
    {
        var list = CrystalGroups.Expand([new PlanEntry { ItemId = CrystalGroups.All, Target = 7, MuleKeeps = 3, MaxMove = 9999 }]);
        Assert.Equal(18, list.Count);
        Assert.All(list, e => { Assert.Equal(7u, e.Target); Assert.Equal(3u, e.MuleKeeps); Assert.Equal(9999u, e.MaxMove); Assert.False(e.Hq); });
        Assert.Equal(Enumerable.Range(2, 18).Select(i => (uint)i), list.Select(e => e.ItemId));
    }

    [Fact]
    public void SubGroupsCoverSixItemsEach()
    {
        Assert.Equal([2u, 3, 4, 5, 6, 7], CrystalGroups.Members(CrystalGroups.Shards));
        Assert.Equal([8u, 9, 10, 11, 12, 13], CrystalGroups.Members(CrystalGroups.Crystals));
        Assert.Equal([14u, 15, 16, 17, 18, 19], CrystalGroups.Members(CrystalGroups.Clusters));
    }

    [Fact]
    public void SpecificRowOverridesGroup()
    {
        var list = CrystalGroups.Expand([
            new PlanEntry { ItemId = CrystalGroups.Shards, Target = 0 },
            new PlanEntry { ItemId = 2, Target = 500 },
        ]);
        Assert.Equal(6, list.Count);
        Assert.Equal(500u, list.Single(e => e.ItemId == 2).Target);
        Assert.Equal(0u, list.Single(e => e.ItemId == 3).Target);
    }

    [Fact]
    public void EarlierGroupWinsAndOtherRowsPassThrough()
    {
        var gil = new PlanEntry { ItemId = 1, Target = 5 };
        var list = CrystalGroups.Expand([new PlanEntry { ItemId = CrystalGroups.Clusters, Target = 1 }, gil, new PlanEntry { ItemId = CrystalGroups.All, Target = 2 }]);
        Assert.Equal(19, list.Count); // 6 clusters, gil, 12 others from "all"
        Assert.Equal(1u, list.Single(e => e.ItemId == 14).Target);
        Assert.Equal(2u, list.Single(e => e.ItemId == 2).Target);
        Assert.Same(gil, list[6]);
    }

    [Fact]
    public void GiveWithGroupPlansPerElement()
    {
        var owned = new System.Collections.Generic.Dictionary<ItemKey, uint> { [new(2, false)] = 20000, [new(3, false)] = 100 };
        var entries = CrystalGroups.Expand([new PlanEntry { ItemId = CrystalGroups.Shards, Target = 0, MaxMove = 9999 }]);
        var (give, _) = TradePlanner.PlanPar(entries, owned, 0, null, PlanMode.Give);
        Assert.Equal(9999u, give.Items[new(2, false)]);
        Assert.Equal(100u, give.Items[new(3, false)]);
    }
}
