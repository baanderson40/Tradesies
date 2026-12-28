using System;
using System.Collections.Generic;
using System.Linq;
using Tradesies.Logic;
using Xunit;

namespace Tradesies.Tests;

public class PresetLookupTests
{
    private static List<PlanPreset> Presets() =>
    [
        new PlanPreset { Name = "Sarg run", Plans = [new Plan(), new Plan()] },
        new PlanPreset { Name = "alpha" },
        new PlanPreset { Name = "Beta" },
    ];

    [Fact]
    public void Find_MatchesExactName()
    {
        var p = PresetLookup.Find(Presets(), "Sarg run");
        Assert.NotNull(p);
        Assert.Equal(2, p!.Plans.Count);
    }

    [Theory]
    [InlineData("sarg RUN")]
    [InlineData("  Sarg run  ")]
    public void Find_IgnoresCaseAndSurroundingSpaces(string typed) =>
        Assert.Equal("Sarg run", PresetLookup.Find(Presets(), typed)!.Name);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("Sarg")]
    [InlineData("Sarg run 2")]
    public void Find_NoMatchIsNull(string? typed) => Assert.Null(PresetLookup.Find(Presets(), typed));

    [Fact]
    public void Sorted_IgnoresCase()
    {
        Assert.Equal(["alpha", "Beta", "Sarg run"], PresetLookup.Sorted(Presets()).Select(p => p.Name).ToArray());
    }
}
