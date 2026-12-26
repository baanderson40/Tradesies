using System.Collections.Generic;
using Tradesies.Logic;
using Xunit;

namespace Tradesies.Tests;

public class PresetTests
{
    private static Plan Sample() => new()
    {
        Name = "A", Mode = PlanMode.Give, Cids = [1, 2],
        Entries = [new PlanEntry { ItemId = 1, Target = 500, MuleKeeps = 7 }],
    };

    [Fact]
    public void CloneIsDeepWithFreshId()
    {
        var a = Sample();
        var b = a.Clone();
        Assert.NotEqual(a.Id, b.Id);
        b.Cids.Add(3);
        b.Entries[0].Target = 9;
        Assert.Equal(2, a.Cids.Count);
        Assert.Equal(500u, a.Entries[0].Target);
        Assert.Equal(7u, b.Entries[0].MuleKeeps);
    }

    [Fact]
    public void FingerprintIgnoresIdsButSeesChanges()
    {
        var a = Sample();
        var b = a.Clone();
        Assert.Equal(Plan.Fingerprint([a]), Plan.Fingerprint([b]));
        b.Entries[0].Target++;
        Assert.NotEqual(Plan.Fingerprint([a]), Plan.Fingerprint([b]));
    }
}
