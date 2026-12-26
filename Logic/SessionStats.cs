using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Tradesies.Logic;

/// <summary>Which way something moved, from the character's point of view.</summary>
public enum Flow
{
    /// <summary>The character handed it to the mule.</summary>
    Gave,

    /// <summary>The character received it from the mule.</summary>
    Received,
}

/// <summary>Per-character and total tallies of what was traded in a session, split into what was given and what was received.</summary>
public sealed class SessionStats
{
    private sealed class Tally
    {
        public readonly Dictionary<ItemKey, uint> Items = [];
        public uint Gil;
        public bool Any => Gil > 0 || Items.Count > 0;
    }

    private sealed class CharTally
    {
        public readonly Tally Gave = new();
        public readonly Tally Received = new();
        public bool Any => Gave.Any || Received.Any;
    }

    private readonly Dictionary<string, CharTally> perChar = [];
    private readonly List<string> order = [];
    private readonly List<(string Name, string Reason)> skipped = [];
    private readonly List<(string Name, string Text)> notes = [];

    /// <summary>Number of successful transfers recorded (used to detect an unproductive pass).</summary>
    public int Moves { get; private set; }

    private readonly object gate = new();

    public int CharactersTraded { get { lock (gate) return perChar.Count(kv => kv.Value.Any); } }

    /// <summary>All gil that moved in either direction.</summary>
    public long TotalGilLong { get { lock (gate) return perChar.Values.Sum(v => (long)v.Gave.Gil + v.Received.Gil); } }
    public uint TotalGil => (uint)TotalGilLong;
    public IReadOnlyList<(string Name, string Reason)> Skipped => skipped;

    /// <summary>All items that moved in either direction.</summary>
    public Dictionary<ItemKey, uint> TotalItems()
    {
        var d = new Dictionary<ItemKey, uint>();
        lock (gate)
            foreach (var c in perChar.Values)
                foreach (var t in new[] { c.Gave, c.Received })
                    foreach (var (k, v) in t.Items) d[k] = d.GetValueOrDefault(k) + v;
        return d;
    }

    public void Add(string character, IEnumerable<KeyValuePair<ItemKey, uint>> items, uint gil, Flow flow = Flow.Gave)
    {
        lock (gate)
        {
            if (!perChar.TryGetValue(character, out var c))
            {
                c = new CharTally();
                perChar[character] = c;
                order.Add(character);
            }

            var t = flow == Flow.Gave ? c.Gave : c.Received;
            foreach (var (k, v) in items) t.Items[k] = t.Items.GetValueOrDefault(k) + v;
            t.Gil += gil;
            Moves++;
        }
    }

    public void Skip(string character, string reason) { lock (gate) skipped.Add((character, reason)); }

    /// <summary>A non-fatal remark shown in the summary (e.g. could not return home).</summary>
    public void Note(string character, string text) { lock (gate) notes.Add((character, text)); }

    public string Summarize(Func<uint, string> itemName)
    {
        lock (gate) return SummarizeLocked(itemName);
    }

    private string SummarizeLocked(Func<uint, string> itemName)
    {
        string Fmt(Tally t)
        {
            var parts = t.Items.Select(kv => $"{itemName(kv.Key.Id)}{(kv.Key.Hq ? " HQ" : "")} x{kv.Value:N0}").ToList();
            if (t.Gil > 0) parts.Add($"{t.Gil:N0} gil");
            return parts.Count == 0 ? "nothing" : string.Join(", ", parts);
        }

        string Both(Tally gave, Tally received)
        {
            var parts = new List<string>();
            if (gave.Any) parts.Add($"gave {Fmt(gave)}");
            if (received.Any) parts.Add($"received {Fmt(received)}");
            return parts.Count == 0 ? "nothing" : string.Join("; ", parts);
        }

        var totalGave = new Tally();
        var totalReceived = new Tally();
        foreach (var c in perChar.Values)
        {
            foreach (var (k, v) in c.Gave.Items) totalGave.Items[k] = totalGave.Items.GetValueOrDefault(k) + v;
            foreach (var (k, v) in c.Received.Items) totalReceived.Items[k] = totalReceived.Items.GetValueOrDefault(k) + v;
            totalGave.Gil += c.Gave.Gil;
            totalReceived.Gil += c.Received.Gil;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Traded with {CharactersTraded} character(s):");
        foreach (var name in order)
        {
            var c = perChar[name];
            sb.AppendLine($"  {name}: {Both(c.Gave, c.Received)}");
        }

        sb.AppendLine($"Total: {Both(totalGave, totalReceived)}");
        foreach (var (name, reason) in skipped) sb.AppendLine($"  skipped {name}: {reason}");
        foreach (var (name, text) in notes) sb.AppendLine($"  note {name}: {text}");
        return sb.ToString().TrimEnd();
    }
}
