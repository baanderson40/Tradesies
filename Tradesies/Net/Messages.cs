using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using Tradesies.Logic;

namespace Tradesies.Net;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MsgType
{
    Hello,        // alt -> mule: connected
    Setup,        // mule -> alt: session parameters
    Ready,        // alt -> mule: logged in as Name@World, standing at the rendezvous
    RoundStart,   // mule -> alt (Collect): please plan round N
    RoundPlan,    // giver -> receiver: what this round will carry (ItemCount, Gil); both 0 = nothing left
    Offered,      // giver -> receiver: window filled (ItemCount, Gil); receiver may lock in
    RoundResult,  // giver -> receiver: round finished, Sent* = what really left the giver, More = still wanted
    CharDone,     // mule -> alt: finished with this character, go on
    PassDone,     // alt -> mule: visited every character in the queue
    Revisit,      // mule -> alt: another pass for the characters in Cids (else Next)
    Queue,        // alt -> mule: the characters (Cids, Worlds) of the pass about to start, in order, so the mule can travel ahead
    Next,         // mule -> alt: this stage is finished, go on to the next one
    RoundAck,     // receiver -> giver: finished with this round (got it, counted it); the giver may start the next one
    Skip,         // either: abort the current character (Text = reason)
    Bye,          // either: session over
}

public sealed class WantEntry
{
    public uint Id { get; set; }
    public bool Hq { get; set; }
    public uint Count { get; set; }

    /// <summary>Plan lines only: how many the mule keeps.</summary>
    public uint Keep { get; set; }

    /// <summary>Plan lines only: the most to move for Give/Collect plans (0 = no limit).</summary>
    public uint Max { get; set; }
}

/// <summary>One plan as the alt tells the mule about it up front (name, mode, entry lines), so the mule can show the whole queue.</summary>
public sealed class PlanSummary
{
    public string Name { get; set; } = "";
    public PlanMode Mode { get; set; }
    public List<WantEntry> Lines { get; set; } = [];
}

public sealed class Message
{
    public MsgType Type { get; set; }
    public string? Text { get; set; }

    // identity
    public ulong Cid { get; set; }
    public string? Name { get; set; }
    public string? World { get; set; }

    // Setup
    public string? MuleWorld { get; set; }
    public string? MuleName { get; set; }
    public ulong MuleCid { get; set; }
    public string? City { get; set; }
    public List<WantEntry> Entries { get; set; } = [];
    public uint Gil { get; set; }
    public float Tolerance { get; set; }
    public float TradeDistance { get; set; }
    public MeetingMode Mode { get; set; }
    public string? CurrentWorld { get; set; }
    public bool DryRun { get; set; }
    public int MaxPasses { get; set; }
    public int Pass { get; set; }
    public List<ulong> Cids { get; set; } = [];
    public List<string> Worlds { get; set; } = [];
    public uint AskGil { get; set; }

    // Bag space of the sender of this message (after its reserve), and the mule's reserve setting in Setup
    public int FreeSlots { get; set; }
    public List<WantEntry> Room { get; set; } = [];
    public int BagReserve { get; set; }

    // Ready: the stage and plan this character is being run with
    public string? Stage { get; set; }
    public PlanMode PlanMode { get; set; }
    public List<WantEntry> Plan { get; set; } = [];

    // Hello: every plan of the run, in run order
    public List<PlanSummary> Plans { get; set; } = [];

    // trade rounds
    public int Round { get; set; }
    public int ItemCount { get; set; }
    public List<WantEntry> SentItems { get; set; } = [];
    public uint SentGil { get; set; }
    public bool More { get; set; }

    static readonly JsonSerializerOptions Opts = new() { IncludeFields = false };

    public string ToJson() => JsonSerializer.Serialize(this, Opts);
    public static Message? FromJson(string json) => JsonSerializer.Deserialize<Message>(json, Opts);
    public override string ToString() => $"{Type}{(Text != null ? $"({Text})" : "")} round={Round} name={Name}";
}
