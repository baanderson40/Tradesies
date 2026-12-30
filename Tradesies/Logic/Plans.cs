using System;
using System.Collections.Generic;
using System.Linq;

namespace Tradesies.Logic;

/// <summary>How a plan moves things between a character and the mule.</summary>
public enum PlanMode
{
    /// <summary>Both ways: the character keeps exactly Target. Surplus goes to the mule, a shortfall is filled by the mule.</summary>
    Par,

    /// <summary>Character to mule only: the character gives everything above Target (it keeps Target) and never receives.</summary>
    Give,

    /// <summary>Mule to character only: the character receives everything the mule holds above MuleKeeps and never gives.</summary>
    Collect,
}

/// <summary>A named list of entries, the way they are traded, and the characters it applies to. Plans run in list order.</summary>
public sealed class Plan
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Plan";
    public PlanMode Mode { get; set; } = PlanMode.Par;
    public bool Enabled { get; set; } = true;
    public List<ulong> Cids { get; set; } = [];
    public List<PlanEntry> Entries { get; set; } = [];

    /// <summary>Deep copy with a fresh id (so a loaded preset never collides with run progress or itself).</summary>
    public Plan Clone() => new()
    {
        Name = Name, Mode = Mode, Enabled = Enabled, Cids = Cids.ToList(),
        Entries = Entries.Select(e => new PlanEntry { ItemId = e.ItemId, Hq = e.Hq, Target = e.Target, MuleKeeps = e.MuleKeeps, MaxMove = e.MaxMove, Enabled = e.Enabled }).ToList(),
    };

    /// <summary>Text that is equal for plan lists with the same content (ids ignored), to tell whether plans changed.</summary>
    public static string Fingerprint(IEnumerable<Plan> plans)
        => string.Join("|", plans.Select(p => $"{p.Name};{(int)p.Mode};{p.Enabled};{string.Join(",", p.Cids)};"
            + string.Join(",", p.Entries.Select(e => $"{e.ItemId}/{e.Hq}/{e.Target}/{e.MuleKeeps}/{e.MaxMove}/{e.Enabled}"))));
}

/// <summary>A named, saved copy of the plan list that can be loaded again later.</summary>
public sealed class PlanPreset
{
    public string Name { get; set; } = "Preset";
    public DateTime SavedAt { get; set; } = DateTime.Now;
    public List<Plan> Plans { get; set; } = [];
}

/// <summary>Legacy: a plan plus characters, used before characters moved onto the plan itself. Only read for migration.</summary>
public sealed class Stage
{
    public string Name { get; set; } = "Stage";
    public string PlanId { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public List<ulong> Cids { get; set; } = [];
}

/// <summary>A stage as the mule saw it arrive (shown read-only on the mule).</summary>
public sealed class SeenStage
{
    public string Name { get; set; } = "";
    public PlanMode Mode { get; set; }
    public List<PlanEntry> Entries { get; set; } = [];
    public DateTime At { get; set; } = DateTime.Now;
}

public static class PlanMigration
{
    /// <summary>First-run upgrade of the old single-plan config: one PAR plan holding the old characters.</summary>
    public static List<Plan> FromLegacy(IEnumerable<PlanEntry> entries, IEnumerable<ulong> cids)
        => [new Plan { Name = "Plan 1", Mode = PlanMode.Par, Entries = entries.ToList(), Cids = cids.ToList() }];

    /// <summary>
    /// Fold stages into plans: plans take the run order of the stages, with the stage's characters and enabled flag.
    /// A plan used by several stages is copied once per extra stage. Plans no stage used are kept at the end.
    /// </summary>
    public static List<Plan> FromStages(IReadOnlyList<Plan> plans, IReadOnlyList<Stage> stages)
    {
        var result = new List<Plan>();
        var used = new HashSet<string>();
        foreach (var st in stages)
        {
            var src = plans.FirstOrDefault(p => p.Id == st.PlanId);
            if (src == null) continue;
            Plan p;
            if (used.Add(src.Id)) { p = src; }
            else
            {
                p = new Plan
                {
                    Name = $"{src.Name} ({st.Name})", Mode = src.Mode,
                    Entries = src.Entries.Select(e => new PlanEntry { ItemId = e.ItemId, Hq = e.Hq, Target = e.Target, MuleKeeps = e.MuleKeeps, MaxMove = e.MaxMove, Enabled = e.Enabled }).ToList(),
                };
            }

            p.Cids = st.Cids.ToList();
            p.Enabled = st.Enabled;
            result.Add(p);
        }

        result.AddRange(plans.Where(p => !used.Contains(p.Id)));
        return result;
    }
}

/// <summary>
/// Plan rows that stand for many crystal items at once. The row's numbers apply to every member separately and
/// the row is expanded into one entry per member right before planning, on both clients.
/// </summary>
public static class CrystalGroups
{
    public const uint All = 0xFFFF0001;
    public const uint Shards = 0xFFFF0002;
    public const uint Crystals = 0xFFFF0003;
    public const uint Clusters = 0xFFFF0004;

    public static readonly uint[] Ids = [All, Shards, Crystals, Clusters];

    public static bool IsGroup(uint id) => id is >= All and <= Clusters;

    public static string Name(uint id) => id switch
    {
        All => "All crystals, shards and clusters",
        Shards => "All shards",
        Crystals => "All crystals",
        Clusters => "All clusters",
        _ => "",
    };

    /// <summary>Item ids in the group: shards 2-7, crystals 8-13, clusters 14-19.</summary>
    public static IEnumerable<uint> Members(uint id) => id switch
    {
        All => Enumerable.Range(2, 18).Select(i => (uint)i),
        Shards => Enumerable.Range(2, 6).Select(i => (uint)i),
        Crystals => Enumerable.Range(8, 6).Select(i => (uint)i),
        Clusters => Enumerable.Range(14, 6).Select(i => (uint)i),
        _ => [],
    };

    /// <summary>
    /// Replace group rows by one entry per member. An entry that names a member itself wins over a group row, and
    /// an earlier group wins over a later one. Other entries pass through unchanged and keep their place.
    /// </summary>
    public static List<PlanEntry> Expand(IEnumerable<PlanEntry> entries)
    {
        var list = entries.ToList();
        var taken = new HashSet<uint>(list.Where(e => !IsGroup(e.ItemId) && !e.Hq).Select(e => e.ItemId));
        var result = new List<PlanEntry>();
        foreach (var e in list)
        {
            if (!IsGroup(e.ItemId)) { result.Add(e); continue; }
            foreach (var id in Members(e.ItemId))
            {
                if (!taken.Add(id)) continue;
                result.Add(new PlanEntry { ItemId = id, Hq = false, Target = e.Target, MuleKeeps = e.MuleKeeps, MaxMove = e.MaxMove, Enabled = e.Enabled });
            }
        }

        return result;
    }
}

/// <summary>Finding a saved preset by the name typed or picked in the Save popup.</summary>
public static class PresetLookup
{
    /// <summary>The preset with this name (ignoring case and surrounding spaces), or null.</summary>
    public static PlanPreset? Find(IEnumerable<PlanPreset> presets, string? name)
    {
        var n = (name ?? "").Trim();
        if (n.Length == 0) return null;
        return presets.FirstOrDefault(p => p.Name.Equals(n, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Presets in the order the Save and Load lists show them.</summary>
    public static List<PlanPreset> Sorted(IEnumerable<PlanPreset> presets) =>
        presets.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
}
