namespace Tradesies.Logic;

/// <summary>
/// Per-call movement options of the MappingTheRealm IPC. Copied from MappingTheRealm's own client so the property names
/// match what the plugin expects (Dalamud serialises it across plugins by name). All members are optional.
/// </summary>
public sealed record MovementOptions
{
    public bool? ReplaceOwnRoute { get; init; }
    public bool? QueueIfBusy { get; init; }
    public bool? EnterHouse { get; init; }
    public bool? StayInZone { get; init; }
    public string? Profile { get; init; }
    public bool? PreferCheapest { get; init; }
    public bool? PreferFastest { get; init; }
    public int? MinimumPaidTravelSavingsSeconds { get; init; }
    public bool? UseMount { get; init; }
    public bool? UseMountRoulette { get; init; }
    public uint? MountId { get; init; }
    public bool? LandAndDismount { get; init; }
    public bool? UseFlight { get; init; }
    public bool? UseSprint { get; init; }
    public uint? MinMountDistance { get; init; }
    public uint? MinRunDistance { get; init; }
    public bool? UseAetherytes { get; init; }
    public bool? UseAethernet { get; init; }
    public bool? UseWarps { get; init; }
    public bool? UseChocoboPorter { get; init; }
    public bool? UseConnectionCheck { get; init; }
    public int? MinimumGilReserve { get; init; }
    public uint[]? ExcludedAetheryteIds { get; init; }
}

/// <summary>The options Tradesies uses for every walk: on foot, in this zone only, replacing its own earlier route.</summary>
public static class NavOptions
{
    public static readonly MovementOptions Walk = new()
    {
        ReplaceOwnRoute = true,
        StayInZone = true,
        UseMount = false,
        UseMountRoulette = false,
        UseFlight = false,
        UseSprint = false,
        LandAndDismount = false,
        UseAetherytes = false,
        UseAethernet = false,
        UseWarps = false,
        UseChocoboPorter = false,
    };
}
