using System.Collections.Generic;
using Tradesies.Logic;
using Xunit;

namespace Tradesies.Tests;

public class RoundCheckTests
{
    private static ItemKey K(uint id, bool hq = false) => new(id, hq);
    private static string Name(ItemKey k) => $"item{k.Id}{(k.Hq ? " HQ" : "")}";

    [Fact]
    public void Same_IsNull() =>
        Assert.Null(RoundCheck.Mismatch(new Dictionary<ItemKey, uint> { [K(5)] = 10 }, 100, new Dictionary<ItemKey, uint> { [K(5)] = 10 }, 100, Name));

    [Fact]
    public void BothEmpty_IsNull() =>
        Assert.Null(RoundCheck.Mismatch(new Dictionary<ItemKey, uint>(), 0, new Dictionary<ItemKey, uint>(), 0, Name));

    [Fact]
    public void CountDiffers_NamesTheItem()
    {
        var d = RoundCheck.Mismatch(new Dictionary<ItemKey, uint> { [K(5)] = 9 }, 0, new Dictionary<ItemKey, uint> { [K(5)] = 10 }, 0, Name);
        Assert.Equal("item5: counted 9, partner sent 10", d);
    }

    [Fact]
    public void NothingArrivedButPartnerSent_ListsEverything()
    {
        var d = RoundCheck.Mismatch(new Dictionary<ItemKey, uint>(), 0,
            new Dictionary<ItemKey, uint> { [K(3)] = 9999, [K(10373)] = 76 }, 1_000_000, Name);
        Assert.Contains("item3: counted 0, partner sent 9,999", d);
        Assert.Contains("item10373: counted 0, partner sent 76", d);
        Assert.Contains("gil: counted 0, partner sent 1,000,000", d);
    }

    [Fact]
    public void ExtraItemCountedLocally_IsReported()
    {
        var d = RoundCheck.Mismatch(new Dictionary<ItemKey, uint> { [K(7, true)] = 2 }, 0, new Dictionary<ItemKey, uint>(), 0, Name);
        Assert.Equal("item7 HQ: counted 2, partner sent 0", d);
    }

    [Fact]
    public void GilOnly_IsReported() =>
        Assert.Equal("gil: counted 5, partner sent 6", RoundCheck.Mismatch(new Dictionary<ItemKey, uint>(), 5, new Dictionary<ItemKey, uint>(), 6, Name));
}
