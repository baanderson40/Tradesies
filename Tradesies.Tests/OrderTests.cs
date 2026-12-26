using System.Linq;
using Tradesies.Logic;
using Xunit;

namespace Tradesies.Tests;

public class OrderTests
{
    static string Dc(string w) => w switch { "Coeurl" or "Malboro" => "Crystal", "Adamantoise" => "Aether", _ => "Primal" };

    [Fact]
    public void MuleDcFirstThenMuleWorldFirstThenGroupedByWorld()
    {
        var chars = new[] { "Cactuar", "Malboro", "Coeurl", "Adamantoise", "Malboro", "Coeurl" };
        var o = CharacterOrder.ForMuleVisits(chars, w => w, Dc, "Crystal", "Coeurl");
        Assert.Equal(new[] { "Coeurl", "Coeurl", "Malboro", "Malboro", "Adamantoise", "Cactuar" }, o.ToArray());
    }

    [Fact]
    public void NextWorldFollowsTheQueue()
    {
        var cids = new ulong[] { 1, 2, 3 };
        var worlds = new[] { "A", "B", "C" };
        Assert.Equal("B", CharacterOrder.NextWorld(cids, worlds, 1));
        Assert.Equal("C", CharacterOrder.NextWorld(cids, worlds, 2));
        Assert.Null(CharacterOrder.NextWorld(cids, worlds, 3));   // last in the queue
        Assert.Null(CharacterOrder.NextWorld(cids, worlds, 99));  // unknown
    }
}
