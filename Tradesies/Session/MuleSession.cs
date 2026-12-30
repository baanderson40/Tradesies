using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Tradesies.Game;
using Tradesies.Logic;
using Tradesies.Net;

namespace Tradesies.Session;

/// <summary>
/// Mule side: stand at the rendezvous and act as the pool. Each arriving alt gives its surplus (above target)
/// and receives its shortfall (below target) from whatever the mule holds. Characters left short are
/// revisited in later passes once the mule has more stock.
/// </summary>
public sealed class MuleSession(Configuration cfg, SessionStats stats, Action<string> setStatus, Action save, RunProgress progress)
{
    private static readonly TimeSpan ArrivalTimeout = TimeSpan.FromMinutes(12);
    private static readonly TimeSpan MsgTimeout = TimeSpan.FromSeconds(90);

    private readonly ShortfallTracker tracker = new();

    /// <summary>The run settings the alt client sent (the alt controls the run). Until it connects these are defaults and unused.</summary>
    private Message settings = new() { Type = MsgType.Hello };
    private bool haveSettings;
    private string placedKey = "";

    public async Task Run(CancellationToken ct)
    {
        var myName = await Fw.Run(Travel.CurrentName);
        var myWorld = await Fw.Run(Travel.CurrentWorld);
        var myCid = await Fw.Run(Travel.CurrentCid);
        Log.Info($"mule: starting as {myName}@{myWorld}, port {cfg.Port}; waiting for the alt client's settings before moving");
        haveSettings = false;
        placedKey = "";
        // Forget the plans of earlier runs: the alt sends the current list when it connects.
        cfg.SeenStages.Clear();
        save();

        var listener = new TcpListener(IPAddress.Loopback, cfg.Port);
        listener.Start();
        Log.Info($"mule: listening on 127.0.0.1:{cfg.Port}");
        try
        {
            while (!ct.IsCancellationRequested)
            {
                setStatus("Waiting for alt client to connect");
                progress.Link = "listening";
                using var peer = await PeerFactory.Accept(listener, ct, Log.Debug);
                progress.Link = "connected";
                try
                {
                    await Serve(peer, myName, myWorld, myCid, ct);
                    Log.Info("mule: alt client finished");
                    break;
                }
                catch (PeerAbortException ex) { Log.Warn($"mule: alt client gone: {ex.Message}"); }
            }
        }
        finally
        {
            listener.Stop();
            progress.Link = "";
            await ReturnHome(myWorld, ct);
            setStatus("Idle");
            Log.Info("mule: session ended");
        }
    }

    private async Task Serve(Peer peer, string myName, string myWorld, ulong myCid, CancellationToken ct)
    {
        // The alt sends its settings first; the mule only starts moving once it has them.
        settings = await peer.Expect(TimeSpan.FromSeconds(30), ct, MsgType.Hello);
        haveSettings = true;
        var rv = Cities.Get(settings.City);
        var pos = Cities.Position(rv) ?? throw new InvalidOperationException("no rendezvous position");
        Log.Info($"mule: settings from the alt ({settings.Name}): city {rv.Name}, mode {settings.Mode}, tolerance {settings.Tolerance}, trade distance {settings.TradeDistance}, max passes {settings.MaxPasses}, bag reserve {settings.BagReserve}, dry run {settings.DryRun}");
        RememberSettings();
        RememberPlans(settings.Plans);
        peer.Send(new Message
        {
            Type = MsgType.Setup, MuleName = myName, MuleWorld = myWorld, MuleCid = myCid, City = settings.City,
            Tolerance = settings.Tolerance, TradeDistance = settings.TradeDistance, Mode = settings.Mode, DryRun = settings.DryRun, MaxPasses = settings.MaxPasses, BagReserve = settings.BagReserve,
        });

        // Alts visit the mule: the mule is first to arrive, so it goes to the city now and stands at a random point near the spot.
        // (Mule visits the alts: it waits for the alt's first queue so it knows which world to go to.)
        var key = $"{rv.Name}|{settings.Mode}";
        if (settings.Mode == MeetingMode.AltsVisitMule && placedKey != key)
        {
            setStatus($"Going to {rv.Name}");
            await Travel.TeleportTo(rv, ct);
            await Travel.MoveNear(pos, settings.Tolerance, ct);
            await Fw.Run(Travel.Dismount);
            await Travel.MoveToRandomNear(pos, settings.Tolerance, ct);
            placedKey = key;
        }

        var queueCids = new List<ulong>();
        var queueWorlds = new List<string>();
        var pass = 1;
        var movesAtPassStart = stats.Moves;
        var done = 0;
        while (!ct.IsCancellationRequested)
        {
            setStatus($"Pass {pass}: waiting for next alt ({done} done)");
            var msg = await peer.Expect(ArrivalTimeout, ct, MsgType.Ready, MsgType.PassDone, MsgType.Bye, MsgType.Skip, MsgType.Queue);
            if (msg.Type == MsgType.Queue)
            {
                queueCids = msg.Cids;
                queueWorlds = msg.Worlds;
                Log.Debug($"mule: queue of {queueCids.Count}: {string.Join(", ", queueWorlds)}");
                if (settings.Mode == MeetingMode.MuleVisitsAlts && queueWorlds.Count > 0)
                    await TravelTo(queueWorlds[0], rv, pos, "the first character", ct);
                continue;
            }

            if (msg.Type == MsgType.Bye) { Log.Info("mule: alt said Bye"); return; }
            if (msg.Type == MsgType.Skip)
            {
                // The alt gave up on a character before reaching us (relog or travel failed). Not fatal: record it and keep waiting.
                Log.Warn($"mule: alt skipped {msg.Name ?? "a character"} before arriving: {msg.Text}");
                stats.Skip($"{msg.Name ?? "?"} ({msg.World})", msg.Text ?? "skipped");
                await TravelAhead(queueCids, queueWorlds, msg.Cid, rv, pos, ct);
                continue;
            }

            if (msg.Type == MsgType.PassDone)
            {
                var moves = stats.Moves - movesAtPassStart;
                var owned = await Fw.Run(Inventory.Totals);
                var gil = await Fw.Run(Inventory.Gil);
                var revisit = tracker.Revisitable(owned, gil);
                Log.Info($"mule: pass {pass} done, {moves} transfers, {tracker.Count} still short, {revisit.Count} fillable now");
                if (ShortfallTracker.ShouldRevisit(pass, settings.MaxPasses, moves, revisit.Count))
                {
                    pass++;
                    movesAtPassStart = stats.Moves;
                    Log.Info($"mule: starting pass {pass}, revisiting {string.Join(", ", revisit.Select(r => r.Name))}");
                    peer.Send(new Message { Type = MsgType.Revisit, Pass = pass, Cids = revisit.Select(r => r.Cid).ToList() });
                    continue;
                }

                // This stage is over: forget its shortfalls and let the alt client move to the next stage.
                tracker.Reset();
                pass = 1;
                movesAtPassStart = stats.Moves;
                peer.Send(new Message { Type = MsgType.Next });
                continue;
            }

            progress.PlanName = msg.Stage ?? "";
            progress.CharName = msg.Name ?? "";
            progress.Pass = pass;
            Log.Info($"mule: {msg.Name}@{msg.World} arrived (plan '{msg.Stage}', {msg.PlanMode}, pass {pass})");
            RecordSeen(msg);
            setStatus($"Pass {pass}: trading with {msg.Name}");
            try
            {
                if (settings.Mode == MeetingMode.MuleVisitsAlts) await GoToAlt(msg, rv, pos, ct);
                await TradeWith(peer, msg, ct);
                done++;
                peer.Send(new Message { Type = MsgType.CharDone });
                await TravelAhead(queueCids, queueWorlds, msg.Cid, rv, pos, ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (PeerAbortException ex) when (ex.Message.StartsWith("Skip"))
            {
                Log.Warn($"mule: alt skipped: {ex.Message}");
                stats.Skip($"{msg.Name ?? "?"} ({msg.World})", ex.Message);
            }
            catch (Exception ex) when (ex is TimeoutException or InvalidOperationException)
            {
                Log.Error($"mule: trade with {msg.Name} failed", ex);
                stats.Skip($"{msg.Name ?? "?"} ({msg.World})", ex.Message);
                try { peer.Send(new Message { Type = MsgType.Skip, Text = ex.Message }); } catch { /* peer gone */ }
            }
        }
    }

    /// <summary>
    /// Mule-visits mode: right after finishing a character, go to the world of the next one in the alt's queue
    /// while the alt is still logging in. Failures are only logged: the normal arrival step redoes whatever is missing.
    /// </summary>
    private async Task TravelAhead(IReadOnlyList<ulong> cids, IReadOnlyList<string> worlds, ulong afterCid, Rendezvous rv, Vector3 pos, CancellationToken ct)
    {
        if (settings.Mode != MeetingMode.MuleVisitsAlts || ct.IsCancellationRequested) return;
        var next = CharacterOrder.NextWorld(cids, worlds, afterCid);
        if (string.IsNullOrEmpty(next)) return;
        await TravelTo(next, rv, pos, "the next character", ct);
    }

    /// <summary>
    /// Mule-visits mode: go to a character's world and wait at the meeting spot while the alt logs in.
    /// Failures are only logged: the normal arrival step redoes whatever is missing.
    /// </summary>
    private async Task TravelTo(string next, Rendezvous rv, Vector3 pos, string label, CancellationToken ct)
    {
        try
        {
            if (await Fw.Run(Travel.CurrentWorld) == next && await Fw.Run(Travel.Territory) == rv.TerritoryId) { Log.Debug($"mule: already on {next} in {rv.Name}, staying"); return; }
            setStatus($"Traveling ahead to {next}");
            Log.Info($"mule: traveling ahead to {next} for {label}");
            await Travel.ChangeWorldIfNeeded(next, ct, rv);
            await Travel.TeleportTo(rv, ct);
            await Travel.MoveNear(pos, settings.Tolerance, ct);
            await Fw.Run(Travel.Dismount);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"mule: traveling ahead to {next} failed ({ex.Message}); will retry when the alt arrives");
        }
    }

    /// <summary>Mule-visits mode: change to the alt's world, then walk to the meeting spot there.</summary>
    private async Task GoToAlt(Message alt, Rendezvous rv, Vector3 pos, CancellationToken ct)
    {
        var altWorld = alt.CurrentWorld ?? alt.World ?? "";
        setStatus($"Traveling to {altWorld} for {alt.Name}");
        Log.Info($"mule: going to {altWorld} to meet {alt.Name}");
        if (altWorld.Length > 0) await Travel.ChangeWorldIfNeeded(altWorld, ct, rv);
        await Travel.TeleportTo(rv, ct);
        await Travel.MoveNear(pos, settings.Tolerance, ct);
        await Fw.Run(Travel.Dismount);

        // The alt arrived first: stand at a random point around it.
        var other = await Fw.WaitFor(() => TradeUi.FindPlayer(alt.Cid, alt.Name ?? "", alt.World ?? ""), TimeSpan.FromSeconds(45), $"see {alt.Name}", ct);
        var otherPos = await Fw.Run(() => other.Position);
        await Travel.PlaceAround(otherPos, settings.TradeDistance, ct);
    }

    /// <summary>Mule-visits mode: send the mule back to its own world when the run is over.</summary>
    private async Task ReturnHome(string homeWorld, CancellationToken ct)
    {
        if (!haveSettings || settings.Mode != MeetingMode.MuleVisitsAlts || ct.IsCancellationRequested || homeWorld.Length == 0) return;
        try
        {
            if (!await Fw.Run(Travel.LoggedIn) || await Fw.Run(Travel.CurrentWorld) == homeWorld) return;
            setStatus($"Returning to {homeWorld}");
            Log.Info($"mule: returning to home world {homeWorld}");
            await Travel.ChangeWorldIfNeeded(homeWorld, ct, Cities.Get(settings.City));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"mule: could not return to {homeWorld}: {ex.Message}");
            stats.Note("(mule)", $"could not return to {homeWorld}");
        }
    }

    /// <summary>Keep the alt's settings so the Settings tab can show them (read-only) on the mule.</summary>
    private void RememberSettings()
    {
        try
        {
            cfg.Received = new ReceivedSetup
            {
                From = settings.Name ?? "",
                City = Enum.TryParse<City>(settings.City, out var c) ? c : City.Limsa,
                Tolerance = settings.Tolerance, TradeDistance = settings.TradeDistance, Mode = settings.Mode,
                MaxPasses = settings.MaxPasses, BagReserve = settings.BagReserve, DryRun = settings.DryRun,
                At = DateTime.Now,
            };
            save();
        }
        catch (Exception ex) { Log.Warn($"mule: could not store the alt's settings: {ex.Message}"); }
    }

    /// <summary>Say which plan entries the mule has nothing (above its reserve) to hand over for, so an empty mule is easy to spot.</summary>
    private static void LogNothingToGive(IEnumerable<PlanEntry> empty)
    {
        var names = empty.Select(e => e.IsGil ? "Gil" : Inventory.ItemName(e.ItemId)).ToList();
        if (names.Count == 0) return;
        var shown = string.Join(", ", names.Take(10));
        Log.Info($"mule: nothing to hand over for {shown}{(names.Count > 10 ? $" and {names.Count - 10} more" : "")} (none in stock above the reserve)");
    }

    private static List<PlanEntry> PlanFrom(IEnumerable<WantEntry> lines)
        => lines.Select(l => new PlanEntry { ItemId = l.Id, Hq = l.Hq, Target = l.Count, MuleKeeps = l.Keep, MaxMove = l.Max }).ToList();

    /// <summary>Remember the stage that just arrived so the mule UI can show it (read-only).</summary>
    private void RememberPlans(List<PlanSummary> plans)
    {
        if (plans.Count == 0) return;
        try
        {
            cfg.SeenStages = plans.Select(p => new SeenStage { Name = p.Name, Mode = p.Mode, Entries = PlanFrom(p.Lines), At = DateTime.Now }).ToList();
            save();
            Log.Debug($"mule: received {plans.Count} plans: {string.Join(", ", plans.Select(p => p.Name))}");
        }
        catch (Exception ex) { Log.Warn($"mule: could not store the plan list: {ex.Message}"); }
    }

    private void RecordSeen(Message m)
    {
        try
        {
            var name = m.Stage ?? "";
            var seen = cfg.SeenStages.FirstOrDefault(s => s.Name == name);
            if (seen == null) { seen = new SeenStage { Name = name }; cfg.SeenStages.Add(seen); }
            seen.Mode = m.PlanMode;
            seen.Entries = PlanFrom(m.Plan);
            seen.At = DateTime.Now;
            save();
        }
        catch (Exception ex) { Log.Warn($"mule: could not store stage: {ex.Message}"); }
    }

    private static Want WantFrom(IEnumerable<WantEntry> entries, uint gil)
    {
        var w = new Want { Gil = gil };
        foreach (var e in entries) if (e.Count > 0) w.Items[new ItemKey(e.Id, e.Hq)] = e.Count;
        return w;
    }

    private async Task TradeWith(Peer peer, Message alt, CancellationToken ct)
    {
        var runner = new RoundRunner(peer, alt.Name ?? "", alt.Cid, alt.World ?? "", settings.TradeDistance);
        var mode = alt.PlanMode;
        var entries = CrystalGroups.Expand(PlanFrom(alt.Plan));
        var who = $"{alt.Name} ({alt.World})";
        Log.Info($"mule: {alt.Name}: plan '{alt.Stage}', {mode}, {entries.Count(e => e.Enabled)} entries");
        await Fw.WaitUntil(() => TradeUi.FindPlayer(alt.Cid, alt.Name ?? "", alt.World ?? "") != null,
            TimeSpan.FromSeconds(30), $"see {alt.Name}", ct);

        // ---- Phase A: the alt gives its surplus to the mule ----
        var askFromAlt = new Want();
        // No round cap: every round must move something (a round that moves nothing aborts the character),
        // and each round reduces what is still owed, so this always terminates.
        for (var round = 0; mode != PlanMode.Collect; round++)
        {
            Log.Info($"mule: [A] round {round} with {alt.Name} (receive surplus)");
            var caps = await Fw.Run(Inventory.Crystals);
            var myGil = await Fw.Run(Inventory.Gil);
            var start = new Message { Type = MsgType.RoundStart, Round = round, Entries = RoundRunner.ToEntries(caps), Gil = myGil };
            RoundRunner.AddBag(start, await Fw.Run(() => Inventory.BagSpace(settings.BagReserve)));
            peer.Send(start);
            var plan = await peer.Expect(MsgTimeout, ct, MsgType.RoundPlan);
            askFromAlt = WantFrom(plan.Entries, plan.AskGil);
            if (plan.ItemCount == 0 && plan.Gil == 0) { Log.Info("mule: alt has no (more) surplus"); break; }
            if (settings.DryRun) { Log.Info($"mule: DRY RUN - would receive {plan.ItemCount} stacks and {plan.Gil} gil from {alt.Name}"); break; }

            var (got, gotGil) = await runner.Receive(true, ct);
            var result = await peer.Expect(MsgTimeout, ct, MsgType.RoundResult);
            Log.Info($"mule: alt reports sent {result.SentItems.Count} stacks, {result.SentGil} gil, more={result.More}");
            if (got.Count == 0 && gotGil == 0) throw new InvalidOperationException("trade completed but nothing arrived");
            var reported = RoundRunner.FromEntries(result.SentItems);
            if (RoundCheck.Mismatch(got, gotGil, reported, result.SentGil, k => Inventory.ItemName(k.Id)) is { } diff)
                Log.Warn($"mule: received amounts differ from the alt's report: {diff}");
            stats.Add(who, got, gotGil, Flow.Gave);
            if (!result.More) break;
        }

        if (mode == PlanMode.Give)
        {
            tracker.Clear(alt.Cid);
            Log.Info($"mule: {alt.Name} gave everything above its keep amounts");
            return;
        }

        if (mode == PlanMode.Collect)
        {
            var haveNow = await Fw.Run(Inventory.Totals);
            var gilHave = await Fw.Run(Inventory.Gil);
            askFromAlt = TradePlanner.PlanCollect(entries, haveNow, gilHave, Log.Debug);
            LogNothingToGive(entries.Where(e => e.Enabled && e.ItemId != 0 && (e.IsGil ? gilHave : haveNow.GetValueOrDefault(e.Key)) <= e.MuleKeeps));
        }

        // ---- Phase B: the mule covers the alt's shortfall from its stock ----
        if (askFromAlt.IsEmpty)
        {
            Log.Info(mode == PlanMode.Collect ? $"mule: nothing above the reserve to hand to {alt.Name}" : $"mule: {alt.Name} has no shortfall");
            tracker.Clear(alt.Cid);
            return;
        }

        Log.Info(mode == PlanMode.Collect ? $"mule: handing {alt.Name}: {askFromAlt}" : $"mule: {alt.Name} is short: {askFromAlt}");
        var (ownedR, gilR) = TradePlanner.AfterReserve(entries, await Fw.Run(Inventory.Totals), await Fw.Run(Inventory.Gil));
        var stock = TradePlanner.ClampToStock(askFromAlt, ownedR, gilR);
        foreach (var (k, v) in askFromAlt.Items)
            if (stock.Items.GetValueOrDefault(k) < v)
                Log.Warn($"mule: can give only {stock.Items.GetValueOrDefault(k):N0} of {v:N0} {Inventory.ItemName(k.Id)} (has {ownedR.GetValueOrDefault(k):N0} after the reserve)");
        if (stock.Gil < askFromAlt.Gil) Log.Warn($"mule: can give only {stock.Gil:N0} of {askFromAlt.Gil:N0} gil (has {gilR:N0} after the reserve)");
        if (settings.DryRun)
        {
            Log.Info($"mule: DRY RUN - mule could give {alt.Name}: {stock}");
            return;
        }

        var remaining = askFromAlt.Clone();
        var giveWant = stock.Clone();
        var recvCrystals = RoundRunner.FromEntries(alt.Entries);
        var recvGil = alt.Gil;
        var recvBag = RoundRunner.BagFrom(alt);
        for (var round = 0; !giveWant.IsEmpty; round++)
        {
            Log.Info($"mule: [B] round {round} with {alt.Name} (give shortfall)");
            var slots = await Fw.Run(Inventory.TradableSlots);
            var gilNow = await Fw.Run(Inventory.Gil);
            var effective = TradePlanner.ClampToReceiver(giveWant, recvCrystals, recvGil, Log.Debug);
            effective = TradePlanner.ClampToBags(effective, recvBag, Inventory.StackSize, Log.Debug);
            var plan = TradePlanner.PlanRound(effective, gilNow, slots, Log.Debug);
            peer.Send(new Message { Type = MsgType.RoundPlan, Round = round, ItemCount = plan.Items.Count, Gil = plan.Gil });
            if (plan.IsEmpty) { Log.Info("mule: nothing more to give (or receiver is full)"); break; }

            var (sent, sentGil) = await runner.Give(true, plan, ct);
            if (sent.Count == 0 && sentGil == 0) throw new InvalidOperationException("trade completed but nothing left the inventory");
            giveWant.Subtract(sent, sentGil);
            remaining.Subtract(sent, sentGil);
            stats.Add(who, sent, sentGil, Flow.Received);
            foreach (var (k, v) in sent) if (k.Id is >= 2 and <= 19 && !k.Hq) recvCrystals[k] = recvCrystals.GetValueOrDefault(k) + v;
            foreach (var (k, v) in sent) recvBag.Received(k, v, Inventory.StackSize(k.Id));
            recvGil += sentGil;
            peer.Send(new Message { Type = MsgType.RoundResult, Round = round, SentItems = RoundRunner.ToEntries(sent), SentGil = sentGil, More = !giveWant.IsEmpty });
            // Wait until the alt has finished counting this round before opening the next trade window.
            try { await peer.Expect(TimeSpan.FromSeconds(30), ct, MsgType.RoundAck); }
            catch (TimeoutException) { Log.Warn($"mule: no acknowledgement for round {round} from {alt.Name} in 30s; continuing"); }
        }

        if (mode == PlanMode.Par)
        {
            tracker.Record(alt.Cid, alt.Name ?? "?", remaining);
            Log.Info(remaining.IsEmpty ? $"mule: {alt.Name} is now at target" : $"mule: {alt.Name} still short: {remaining}");
        }
        else Log.Info($"mule: finished collecting for {alt.Name}");
    }
}
