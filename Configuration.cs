using System;
using System.Collections.Generic;
using Dalamud.Configuration;
using Tradesies.Logic;

namespace Tradesies;

public enum Role { Mule, Alt }

public enum City { Limsa, Gridania, Uldah }

/// <summary>Settings the mule client last received from the alt client (shown read-only in Mule mode).</summary>
[Serializable]
public sealed class ReceivedSetup
{
    public string MuleName = "";
    public string MuleWorld = "";
    /// <summary>Mule client: the character the alt client was logged in as when it sent these settings.</summary>
    public string From = "";
    public City City = City.Limsa;
    public float Tolerance = 5f;
    public float TradeDistance = 3f;
    public MeetingMode Mode = MeetingMode.MuleVisitsAlts;
    public int MaxPasses = 3;
    public int BagReserve;
    public bool DryRun;
    public DateTime At = DateTime.Now;
}

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    public Role Role = Role.Mule;

    /// <summary>Window colour theme id (eorzea-dark or ishgard-frost).</summary>
    public string Theme = "eorzea-dark";
    public City City = City.Limsa;

    /// <summary>Tolerance (yalms) around the meeting spot when walking to it.</summary>
    public float ApproachTolerance = 5f;

    /// <summary>Distance (yalms) characters must be within of each other before a trade is started.</summary>
    public float TradeDistance = 3f;

    /// <summary>Who travels: alts visit the mule's world, or the mule visits each alt's world.</summary>
    public MeetingMode Mode = MeetingMode.MuleVisitsAlts;

    /// <summary>Alt: after finishing a character, send it back to its home world before logging out.</summary>
    public bool ReturnHome = true;

    /// <summary>Legacy single plan (before plans/stages); migrated into <see cref="Plans"/> on load.</summary>
    public List<PlanEntry> Entries = [];

    /// <summary>Plans in run order (alt client), each with its characters. Item id 1 = gil.</summary>
    public List<Plan> Plans = [];

    /// <summary>Saved plan lists the user can load again (alt client).</summary>
    public List<PlanPreset> Presets = [];

    /// <summary>Legacy stages (read once to migrate into <see cref="Plans"/>, then cleared).</summary>
    public List<Stage> Stages = [];

    /// <summary>Stages the mule has seen arrive, shown read-only in Mule mode.</summary>
    public List<SeenStage> SeenStages = [];

    /// <summary>Create the default plan and stage on first run or when upgrading from the single-plan config.</summary>
    public void Migrate()
    {
        if (Plans.Count == 0)
        {
            Plans = PlanMigration.FromLegacy(Entries, EnabledCharacters);
            Entries = [];
            Stages = [];
            return;
        }

        if (Stages.Count > 0)
        {
            Plans = PlanMigration.FromStages(Plans, Stages);
            Stages = [];
        }
    }

    /// <summary>Maximum number of passes over the characters (later passes only revisit characters still short).</summary>
    public int MaxPasses = 3;

    /// <summary>Bag slots every character keeps free: a receiver is never filled past this (set on the mule).</summary>
    public int BagReserve;

    /// <summary>Legacy: CIDs of enabled characters (now chosen per stage).</summary>
    public HashSet<ulong> EnabledCharacters = [];

    /// <summary>Localhost TCP port the two game clients use to talk.</summary>
    public int Port = 47811;

    public bool DebugLogging = true;

    /// <summary>Plan and log what would be traded, but never open a trade.</summary>
    public bool DryRun = false;

    /// <summary>Show the stages and ask for confirmation before the alt client starts.</summary>
    public bool ConfirmStart = true;

    /// <summary>Suppress AutoRetainer while a session runs so it doesn't fight relogs/travel.</summary>
    public bool SuppressAutoRetainer = true;

    /// <summary>Last setup received from the mule (Alt mode only).</summary>
    public ReceivedSetup? Received;
}
