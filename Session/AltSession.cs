using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tradesies.Game;
using Tradesies.Logic;
using Tradesies.Net;

namespace Tradesies.Session;

/// <summary>
/// Alt side: cycle through enabled characters, go to the mule, give surplus / receive shortfall (PAR), move on.
/// After a pass the mule may ask for a revisit of characters that were left short.
/// </summary>
public sealed class AltSession(Configuration cfg, Characters characters, SessionStats stats, Action<string> setStatus, RunProgress progress)
{
    private static readonly TimeSpan MsgTimeout = TimeSpan.FromMinutes(8);

    private Peer peer = null!;

    public async Task Run(CancellationToken ct)
    {
        try { await RunCore(ct); }
        finally { peer?.Dispose(); progress.Link = ""; }
    }

    /// <summary>The connection dropped: connect again, say Hello and take the setup (the mule starts that pass over).</summary>
    private async Task<Peer> Reconnect(CancellationToken ct)
    {
        Log.Warn("alt: connection to the mule lost, reconnecting");
        setStatus("Reconnecting to mule client");
        peer.Dispose();
        var p = await PeerFactory.Connect(cfg.Port, TimeSpan.FromSeconds(60), ct, Log.Debug);
        p.Send(await HelloMessage());
        await p.Expect(TimeSpan.FromSeconds(30), ct, MsgType.Setup);
        Log.Info("alt: reconnected to the mule");
        return p;
    }

    private async Task RunCore(CancellationToken ct)
    {
        var all = characters.GetAll().ToList();
        if (all.Count == 0) throw new InvalidOperationException("No characters found: the list comes from AutoRetainer.");
        Log.Info($"alt: {all.Count} known characters: {string.Join(", ", all.Select(c => $"{c.Name}@{c.World}"))}");

        setStatus("Connecting to mule client");
        progress.Link = "connecting";
        peer = await PeerFactory.Connect(cfg.Port, TimeSpan.FromSeconds(30), ct, Log.Debug);
        peer.Send(await HelloMessage());
        var setup = await peer.Expect(TimeSpan.FromSeconds(30), ct, MsgType.Setup);
        progress.Link = "connected";
        Log.Info($"alt: setup from mule {setup.MuleName}@{setup.MuleWorld}, city {setup.City}, dryRun={setup.DryRun}");

        var rv = Cities.Get(setup.City);
        var pos = Cities.Position(rv) ?? throw new InvalidOperationException("no rendezvous position");

        var stages = BuildPlans(all);
        if (stages.Count == 0) throw new InvalidOperationException("Nothing to run: add characters to at least one enabled plan with items (Plans tab).");
        var muleDc = Travel.DataCenterOf(setup.MuleWorld ?? "");

        var stageNo = 0;
        foreach (var (plan, chars) in stages)
        {
            stageNo++;
            progress.PlanId = plan.Id;
            progress.PlanName = plan.Name;
            progress.PlanIndex = stageNo;
            progress.PlanCount = stages.Count;
            var queue = chars;
            if (setup.Mode == MeetingMode.MuleVisitsAlts)
                queue = CharacterOrder.ForMuleVisits(chars, c => c.World, Travel.DataCenterOf, muleDc, setup.MuleWorld ?? "");
            Log.Info($"alt: ==== plan {stageNo}/{stages.Count} '{plan.Name}' ({plan.Mode}), {queue.Count} characters: {string.Join(", ", queue.Select(c => $"{c.Name}@{c.World}"))}");
            var lines = PlanLines(plan);
            var pass = 1;
            while (queue.Count > 0)
            {
                if (setup.Mode == MeetingMode.MuleVisitsAlts)
                {
                    // Tell the mule the order so it can already travel to the next world while we log in.
                    try { peer.Send(new Message { Type = MsgType.Queue, Cids = queue.Select(q => q.CID).ToList(), Worlds = queue.Select(q => q.World).ToList() }); }
                    catch (PeerAbortException) { /* reconnects before Ready */ }
                }

                var index = 0;
                foreach (var c in queue)
                {
                    index++;
                    progress.CharIndex = index;
                    progress.CharCount = queue.Count;
                    progress.CharName = c.Name;
                    progress.Pass = pass;
                    ct.ThrowIfCancellationRequested();
                    setStatus($"{plan.Name} pass {pass} [{index}/{queue.Count}] {c.Name}");
                    Log.Info($"alt: ---- plan '{plan.Name}', pass {pass}, character {index}/{queue.Count}: {c.Name}@{c.World} ----");
                    var returnNeeded = false;
                    try
                    {
                        await Prepare(c, setup, rv, pos, ct);
                        returnNeeded = setup.Mode == MeetingMode.AltsVisitMule; // always go back to the home world after trading
                        var caps = await Fw.Run(Inventory.Crystals);
                        var myGil = await Fw.Run(Inventory.Gil);
                        if (!peer.Connected) peer = await Reconnect(ct);
                        var readyBag = await Fw.Run(() => Inventory.BagSpace(setup.BagReserve));
                        var ready = new Message
                        {
                            Type = MsgType.Ready, Cid = await Fw.Run(Travel.CurrentCid), Name = c.Name, World = c.World, CurrentWorld = await Fw.Run(Travel.CurrentWorld),
                            Entries = RoundRunner.ToEntries(caps), Gil = myGil,
                            Stage = plan.Name, PlanMode = plan.Mode, Plan = lines,
                        };
                        RoundRunner.AddBag(ready, readyBag);
                        peer.Send(ready);
                        await Trade(peer, setup, plan, $"{c.Name} ({c.World})", ct);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (PeerAbortException ex) { Log.Warn($"alt: mule aborted {c.Name}: {ex.Message}"); stats.Skip($"{c.Name} ({c.World})", ex.Message); }
                    catch (Exception ex)
                    {
                        Log.Error($"alt: {c.Name} failed", ex);
                        stats.Skip($"{c.Name} ({c.World})", ex.Message);
                        try { peer.Send(new Message { Type = MsgType.Skip, Cid = c.CID, Name = c.Name, World = c.World, Text = ex.Message }); } catch { /* ignore */ }
                    }

                    if (returnNeeded) await ReturnHome(c, rv, ct);
                }

                setStatus($"{plan.Name} pass {pass} done, waiting for mule");
                Message next;
                try
                {
                    if (!peer.Connected) peer = await Reconnect(ct);
                    peer.Send(new Message { Type = MsgType.PassDone, Pass = pass, Stage = plan.Name });
                    next = await peer.Expect(MsgTimeout, ct, MsgType.Revisit, MsgType.Next, MsgType.Bye);
                }
                catch (PeerAbortException ex) when (ex.Message.Contains("disconnected"))
                {
                    peer = await Reconnect(ct);
                    peer.Send(new Message { Type = MsgType.PassDone, Pass = pass, Stage = plan.Name });
                    next = await peer.Expect(MsgTimeout, ct, MsgType.Revisit, MsgType.Next, MsgType.Bye);
                }

                if (next.Type == MsgType.Bye) { setStatus("Idle"); Log.Info("alt: mule ended the session"); return; }
                if (next.Type == MsgType.Next) { progress.PlanDone(plan.Id); break; }

                pass++;
                queue = chars.Where(c => next.Cids.Contains(c.CID)).ToList();
                Log.Info($"alt: mule requested revisit pass {pass}: {string.Join(", ", queue.Select(c => c.Name))}");
            }
        }

        try { peer.Send(new Message { Type = MsgType.Bye }); } catch (PeerAbortException) { /* already gone */ }
        setStatus("Idle");
        Log.Info("alt: finished");
    }

    /// <summary>Enabled plans in run order, with the known characters (in AutoRetainer's order) ticked on each.</summary>
    private List<(Plan Plan, List<CharacterInfo> Chars)> BuildPlans(List<CharacterInfo> known)
    {
        var result = new List<(Plan, List<CharacterInfo>)>();
        foreach (var plan in cfg.Plans.Where(x => x.Enabled))
        {
            var chars = known.Where(c => plan.Cids.Contains(c.CID)).ToList();
            if (chars.Count == 0) { Log.Warn($"alt: plan '{plan.Name}' has no characters, skipped"); continue; }
            if (!plan.Entries.Any(e => e.Enabled && e.ItemId != 0)) { Log.Warn($"alt: plan '{plan.Name}' has no enabled entries, skipped"); continue; }
            result.Add((plan, chars));
        }

        return result;
    }

    private static List<WantEntry> PlanLines(Plan plan) => plan.Entries.Where(e => e.Enabled && e.ItemId != 0)
        .Select(e => new WantEntry { Id = e.ItemId, Hq = e.Hq, Count = e.Target, Keep = e.MuleKeeps, Max = e.MaxMove }).ToList();

    /// <summary>The alt controls the run: its settings and the list of plans go to the mule first.</summary>
    private async Task<Message> HelloMessage() => new()
    {
        Plans = cfg.Plans.Where(p => p.Enabled && p.Cids.Count > 0 && p.Entries.Any(e => e.Enabled && e.ItemId != 0))
            .Select(p => new PlanSummary { Name = p.Name, Mode = p.Mode, Lines = PlanLines(p) }).ToList(),
        Type = MsgType.Hello, Name = await Fw.Run(Travel.CurrentName), City = cfg.City.ToString(),
        Tolerance = cfg.ApproachTolerance, TradeDistance = cfg.TradeDistance, Mode = cfg.Mode, DryRun = cfg.DryRun, MaxPasses = cfg.MaxPasses, BagReserve = cfg.BagReserve,
    };

    private async Task Prepare(CharacterInfo c, Message setup, Rendezvous rv, System.Numerics.Vector3 pos, CancellationToken ct)
    {
        var current = await Fw.Run(() => (Travel.CurrentName(), Travel.HomeWorld()));
        if (current.Item1 != c.Name || current.Item2 != c.World)
            await Travel.SwitchCharacter(c.Name, c.World, ct);
        if (setup.Mode == MeetingMode.MuleVisitsAlts)
        {
            // Stay on the home world; the mule comes to us. We are first to arrive: random point near the spot.
            await Travel.TeleportTo(rv, ct);
            await Travel.MoveNear(pos, setup.Tolerance, ct);
            await Fw.Run(Travel.Dismount);
            await Travel.MoveToRandomNear(pos, setup.Tolerance, ct);
            return;
        }

        await Travel.ChangeWorldIfNeeded(setup.MuleWorld ?? c.World, ct, rv);
        await Travel.TeleportTo(rv, ct);
        await Travel.MoveNear(pos, setup.Tolerance, ct);
        await Fw.Run(Travel.Dismount);

        // Walk up to the mule so trade range is satisfied.
        var mule = await Fw.WaitFor(() => TradeUi.FindPlayer(setup.MuleCid, setup.MuleName ?? "", setup.MuleWorld ?? ""),
            TimeSpan.FromSeconds(45), $"see mule {setup.MuleName}", ct);
        var mulePos = await Fw.Run(() => mule.Position);
        var d = await Fw.Run(() => Travel.Dist(mulePos));
        Log.Debug($"alt: distance to mule {d:0.0}");
        // We are second to arrive: stand at a random point around the mule, in trade range but not on top of it.
        await Travel.PlaceAround(mulePos, setup.TradeDistance, ct);
        d = await Fw.Run(() => Travel.Dist(mulePos));
        for (var i = 0; i < 3 && d > setup.TradeDistance + 0.3f; i++)
        {
            await Travel.MoveNear(mulePos, Math.Max(1f, setup.TradeDistance - 0.5f), ct);
            mulePos = await Fw.Run(() => mule.Position);
            d = await Fw.Run(() => Travel.Dist(mulePos));
            Log.Debug($"alt: distance to mule after approach {d:0.0}");
        }

        if (d > setup.TradeDistance + 0.3f) throw new InvalidOperationException($"could not get within trade range of the mule ({d:0.0}y)");
    }

    /// <summary>Send the character back to its home world before logging out of it.</summary>
    private async Task ReturnHome(CharacterInfo c, Rendezvous rv, CancellationToken ct)
    {
        try
        {
            if (await Fw.Run(Travel.CurrentWorld) == c.World) return;
            setStatus($"Returning {c.Name} to {c.World}");
            Log.Info($"alt: returning {c.Name} to home world {c.World}");
            await Travel.ChangeWorldIfNeeded(c.World, ct, rv);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Warn($"alt: could not return {c.Name} to {c.World}: {ex.Message}");
            stats.Note($"{c.Name} ({c.World})", $"could not return to {c.World}");
        }
    }

    private async Task Trade(Peer peer, Message setup, Plan stagePlan, string myName, CancellationToken ct)
    {
        var runner = new RoundRunner(peer, setup.MuleName ?? "", setup.MuleCid, setup.MuleWorld ?? "", setup.TradeDistance);
        var entries = CrystalGroups.Expand(stagePlan.Entries);
        Want? give = null;
        Want ask = new();

        while (!ct.IsCancellationRequested)
        {
            setStatus("Waiting for mule");
            var msg = await peer.Expect(MsgTimeout, ct, MsgType.RoundStart, MsgType.RoundPlan, MsgType.CharDone);
            if (msg.Type == MsgType.CharDone) { Log.Info("alt: mule says done with this character"); return; }

            if (msg.Type == MsgType.RoundStart)
            {
                // Phase A: we give our surplus.
                if (give == null)
                {
                    var owned = await Fw.Run(Inventory.Totals);
                    var gil = await Fw.Run(Inventory.Gil);
                    (give, ask) = TradePlanner.PlanPar(entries, owned, gil, Log.Debug, stagePlan.Mode);
                }

                var slots = await Fw.Run(Inventory.TradableSlots);
                var gilNow = await Fw.Run(Inventory.Gil);
                var effective = TradePlanner.ClampToReceiver(give, RoundRunner.FromEntries(msg.Entries), msg.Gil, Log.Debug);
                effective = TradePlanner.ClampToBags(effective, RoundRunner.BagFrom(msg), Inventory.StackSize, Log.Debug);
                var plan = TradePlanner.PlanRound(effective, gilNow, slots, Log.Debug);
                peer.Send(new Message
                {
                    Type = MsgType.RoundPlan, Round = msg.Round, ItemCount = plan.Items.Count, Gil = plan.Gil,
                    Entries = RoundRunner.ToEntries(ask.Items), AskGil = ask.Gil,
                });
                if (plan.IsEmpty) { Log.Info("alt: no (more) surplus to give (or mule is full)"); continue; }
                if (setup.DryRun) { Log.Info($"alt: DRY RUN - would give {plan}"); continue; }

                setStatus("Trading (giving surplus)");
                var (sent, sentGil) = await runner.Give(false, plan, ct);
                if (sent.Count == 0 && sentGil == 0) throw new InvalidOperationException("trade completed but nothing left the inventory");
                give.Subtract(sent, sentGil);
                stats.Add(myName, sent, sentGil, Flow.Gave);
                peer.Send(new Message { Type = MsgType.RoundResult, Round = msg.Round, SentItems = RoundRunner.ToEntries(sent), SentGil = sentGil, More = !give.IsEmpty });
            }
            else
            {
                // Phase B: the mule gives us our shortfall.
                if (msg.ItemCount == 0 && msg.Gil == 0) { Log.Info("alt: mule has nothing (more) to give"); continue; }
                setStatus("Trading (receiving shortfall)");
                Dictionary<ItemKey, uint> got;
                uint gotGil;
                try { (got, gotGil) = await runner.Receive(false, ct); }
                catch (PartnerDoneException)
                {
                    Log.Info("alt: the mule finished this character while we waited for a trade window; moving on");
                    continue;
                }

                stats.Add(myName, got, gotGil, Flow.Received);
                var result = await peer.Expect(MsgTimeout, ct, MsgType.RoundResult);
                if (RoundCheck.Mismatch(got, gotGil, RoundRunner.FromEntries(result.SentItems), result.SentGil, k => Inventory.ItemName(k.Id)) is { } diff)
                    Log.Warn($"alt: received amounts differ from the mule's report: {diff}");
                // Tell the mule this round is fully counted, so it does not open the next trade window too early.
                peer.Send(new Message { Type = MsgType.RoundAck, Round = msg.Round });
            }
        }
    }
}
