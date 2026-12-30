using System.Collections.Generic;

namespace Tradesies.Session;

/// <summary>Live position of a run, written by the session and read by the Overview tab.</summary>
public sealed class RunProgress
{
    private readonly object gate = new();
    private readonly List<string> completed = [];

    public volatile string PlanId = "";
    public volatile string PlanName = "";
    public volatile string CharName = "";
    public volatile int PlanIndex;
    public volatile int PlanCount;
    public volatile int Pass;
    public volatile int CharIndex;
    public volatile int CharCount;

    /// <summary>State of the link to the other client for the Settings tab: "", "listening", "connecting" or "connected".</summary>
    public volatile string Link = "";

    public void Reset()
    {
        lock (gate) completed.Clear();
        PlanId = PlanName = CharName = Link = "";
        PlanIndex = PlanCount = Pass = CharIndex = CharCount = 0;
    }

    public void PlanDone(string id) { lock (gate) completed.Add(id); }

    public bool IsDone(string id) { lock (gate) return completed.Contains(id); }
}
