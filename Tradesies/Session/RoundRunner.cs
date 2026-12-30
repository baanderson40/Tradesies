using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tradesies.Game;
using Tradesies.Logic;
using Tradesies.Net;

namespace Tradesies.Session;

/// <summary>One trade window: open it, fill it (giver), lock in, wait for completion. Shared by mule and alt.</summary>
/// <summary>The partner finished with this character while we were still waiting for a trade window.</summary>
public sealed class PartnerDoneException() : Exception("the partner is done with this character");

public sealed class RoundRunner(Peer peer, string partnerName, ulong partnerCid, string partnerWorld, float tradeDistance)
{
    private static readonly TimeSpan MsgTimeout = TimeSpan.FromSeconds(90);

    /// <summary>
    /// Open the trade window. The initiator moves into range, then sends the request; the other side only accepts.
    /// Gives up after a few unanswered requests so a bad position never stalls the run.
    /// </summary>
    private async Task Open(bool initiate, CancellationToken ct)
    {
        var start = DateTime.UtcNow;
        var lastRequest = DateTime.MinValue;
        var lastNudge = DateTime.MinValue;
        var requests = 0;
        var limit = Math.Max(1f, tradeDistance);
        var partnerDone = false;
        await Fw.WaitUntil(() =>
        {
            if (TradeUi.TradeOpen) return true;
            if (!initiate && peer.CharDonePending) { partnerDone = true; return true; }
            if (TradeUi.AnswerYesNo(partnerName)) return false;
            if (!initiate) return false;

            var p = TradeUi.FindPlayer(partnerCid, partnerName, partnerWorld);
            if (p == null) { Log.Warn($"round: partner {partnerName} not visible"); return false; }

            var d = Travel.Dist(p.Position);
            if (d > limit + 0.3f)
            {
                // Out of trade range: walk toward the partner instead of sending a request that cannot work.
                if (!Nav.NudgeActive && DateTime.UtcNow - lastNudge > TimeSpan.FromSeconds(3))
                {
                    lastNudge = DateTime.UtcNow;
                    Log.Info($"round: partner {d:0.0}y away (limit {limit:0.0}), stepping closer");
                    Nav.NudgeToward(p.Position, Math.Max(1f, limit - 0.5f));
                }

                return false;
            }

            Nav.StopNudge();
            if (DateTime.UtcNow - lastRequest < TimeSpan.FromSeconds(5)) return false;
            if (requests >= 4)
                throw new InvalidOperationException($"no trade window after {requests} requests (partner distance {d:0.0}y, limit {limit:0.0}y)");

            Log.Debug($"round: partner distance {d:0.0}");
            if (TradeUi.Request(p)) { lastRequest = DateTime.UtcNow; requests++; }
            else lastRequest = DateTime.UtcNow - TimeSpan.FromSeconds(3.5); // retarget, retry shortly
            return false;
        }, TimeSpan.FromSeconds(90), $"trade window with {partnerName}", ct, 250);
        if (partnerDone) throw new PartnerDoneException();

        await Fw.WaitUntil(() => TradeUi.TradeAddonReady(), TimeSpan.FromSeconds(10), "Trade addon ready", ct);
        Log.Info($"round: trade window open with {partnerName} after {(DateTime.UtcNow - start).TotalSeconds:0.0}s");
    }

    /// <summary>
    /// Press Trade. If the trade window is already gone (the trade finished or was cancelled before this step got to run),
    /// there is nothing to press: report done and let the inventory check decide what happened, instead of waiting for a button that never comes.
    /// </summary>
    private static bool LockInUnlessClosed()
    {
        if (!TradeUi.TradeOpen)
        {
            Log.Info("round: the trade window closed before lock-in; checking what changed in the bags");
            return true;
        }

        return TradeUi.LockIn();
    }

    private static async Task WaitComplete(string partnerName, CancellationToken ct)
    {
        await Fw.WaitUntil(() =>
        {
            if (!TradeUi.TradeOpen) return true;
            TradeUi.AnswerYesNo(partnerName);
            // Re-press lock-in if the window reset itself.
            if (TradeUi.LocalState() < 4) TradeUi.LockIn();
            return false;
        }, TimeSpan.FromSeconds(60), "trade to complete", ct, 300);
        Log.Info("round: trade window closed");
    }

    /// <summary>Giver side. Returns what really left the inventory.</summary>
    public async Task<(Dictionary<ItemKey, uint> Items, uint Gil)> Give(bool initiate, TradeRound round, CancellationToken ct)
    {
        var beforeItems = await Fw.Run(Inventory.Totals);
        var beforeGil = await Fw.Run(Inventory.Gil);
        Log.Info($"round: GIVE {round} (have gil {beforeGil})");
        try
        {
            await Open(initiate, ct);

            if (round.Gil > 0)
            {
                await Fw.Retry(() => TradeUi.SetGil(round.Gil), TimeSpan.FromSeconds(10), $"set gil {round.Gil}", ct);
                await Fw.Delay(500, ct);
            }

            for (var i = 0; i < round.Items.Count; i++)
            {
                var o = round.Items[i];
                var idx = i;
                await Fw.Retry(() => TradeUi.OfferStack(o, idx), TimeSpan.FromSeconds(15), $"offer slot {idx} ({o.Key})", ct);
                await Fw.Delay(300, ct);
                // Stacks > 1 prompt for a quantity.
                if (await Fw.Run(TradeUi.NumericPromptOpen))
                    await Fw.Retry(() => TradeUi.SetNumeric(o.Qty), TimeSpan.FromSeconds(5), $"set quantity {o.Qty}", ct);
                await Fw.Delay(400, ct);
            }

            var filled = await Fw.Run(Inventory.HandInFilled);
            Log.Debug($"round: filled {filled}/{round.Items.Count} item slots");
            if (filled != round.Items.Count) throw new InvalidOperationException($"trade window holds {filled} items, expected {round.Items.Count}");

            peer.Send(new Message { Type = MsgType.Offered, ItemCount = round.Items.Count, Gil = round.Gil });
            await Fw.Retry(LockInUnlessClosed, TimeSpan.FromSeconds(20), "lock in", ct);
            await WaitComplete(partnerName, ct);
        }
        catch
        {
            await Fw.Run(TradeUi.Cancel);
            throw;
        }

        await Fw.Delay(800, ct);
        var afterItems = await Fw.Run(Inventory.Totals);
        var afterGil = await Fw.Run(Inventory.Gil);
        var sent = new Dictionary<ItemKey, uint>();
        foreach (var (k, before) in beforeItems)
        {
            var after = afterItems.GetValueOrDefault(k);
            if (before > after) sent[k] = before - after;
        }

        var sentGil = beforeGil > afterGil ? beforeGil - afterGil : 0;
        Log.Info($"round: gave {(sent.Count == 0 ? "no items" : Inventory.Describe(sent))}, gil {sentGil}");
        return (sent, sentGil);
    }

    /// <summary>Receiver side.</summary>
    public async Task<(Dictionary<ItemKey, uint> Items, uint Gil)> Receive(bool initiate, CancellationToken ct)
    {
        var beforeItems = await Fw.Run(Inventory.Totals);
        var beforeGil = await Fw.Run(Inventory.Gil);
        Log.Info("round: RECEIVE");
        try
        {
            await Open(initiate, ct);
            var offered = await peer.Expect(MsgTimeout, ct, MsgType.Offered);
            Log.Debug($"round: partner offers {offered.ItemCount} items + {offered.Gil} gil; local={await Fw.Run(TradeUi.Local)} remote={await Fw.Run(TradeUi.Remote)}");
            await Fw.Delay(1000, ct); // let the offer render
            await Fw.Retry(LockInUnlessClosed, TimeSpan.FromSeconds(20), "lock in", ct);
            await WaitComplete(partnerName, ct);
        }
        catch
        {
            await Fw.Run(TradeUi.Cancel);
            throw;
        }

        await Fw.Delay(800, ct);
        var afterItems = await Fw.Run(Inventory.Totals);
        var afterGil = await Fw.Run(Inventory.Gil);
        var got = afterItems.Where(kv => kv.Value > beforeItems.GetValueOrDefault(kv.Key))
                            .ToDictionary(kv => kv.Key, kv => kv.Value - beforeItems.GetValueOrDefault(kv.Key));
        var gotGil = afterGil > beforeGil ? afterGil - beforeGil : 0;
        Log.Info($"round: received {(got.Count == 0 ? "no items" : Inventory.Describe(got))}, gil {gotGil}");
        return (got, gotGil);
    }

    /// <summary>Put this client's bag space (after its reserve) on an outgoing message.</summary>
    public static void AddBag(Message m, BagSpace b)
    {
        m.FreeSlots = b.FreeSlots;
        m.Room = ToEntries(b.Room);
    }

    public static BagSpace BagFrom(Message m) => new() { FreeSlots = m.FreeSlots, Room = FromEntries(m.Room) };

    public static List<WantEntry> ToEntries(Dictionary<ItemKey, uint> d) =>
        d.Select(kv => new WantEntry { Id = kv.Key.Id, Hq = kv.Key.Hq, Count = kv.Value }).ToList();

    public static Dictionary<ItemKey, uint> FromEntries(IEnumerable<WantEntry> e) =>
        e.ToDictionary(x => new ItemKey(x.Id, x.Hq), x => x.Count);
}
