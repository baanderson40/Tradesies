using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Ipc;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;
using Tradesies.Logic;

namespace Tradesies.Game;

/// <summary>Lifestream (relog/world) and teleport/navigation helpers.</summary>
public static class Travel
{
    public static bool LoggedIn() => Plugin.ObjectsLocalPlayer() != null;

    public static string CurrentName() => Plugin.ObjectsLocalPlayer()?.Name.TextValue ?? "";
    public static string CurrentWorld() => Plugin.ObjectsLocalPlayer()?.CurrentWorld.Value.Name.ExtractText() ?? "";
    public static string HomeWorld() => Plugin.ObjectsLocalPlayer()?.HomeWorld.Value.Name.ExtractText() ?? "";
    public static ulong CurrentCid() => Plugin.PlayerState.ContentId;
    public static uint Territory() => Plugin.ClientState.TerritoryType;

    public static bool Ready() =>
        LoggedIn() && !Plugin.Condition[ConditionFlag.BetweenAreas] && !Plugin.Condition[ConditionFlag.BetweenAreas51]
        && !Plugin.Condition[ConditionFlag.OccupiedInEvent] && !Plugin.Condition[ConditionFlag.Casting]
        && Plugin.ObjectsLocalPlayer()!.IsTargetable;

    private static bool LifestreamBusy()
    {
        try { return Plugin.PluginInterface.GetIpcSubscriber<bool>("Lifestream.IsBusy").InvokeFunc(); }
        catch (Exception ex) { Log.Debug($"lifestream: IsBusy failed: {ex.Message}"); return false; }
    }

    private static bool ArBusy()
    {
        try { return Plugin.PluginInterface.GetIpcSubscriber<bool>("AutoRetainer.PluginState.IsBusy").InvokeFunc(); }
        catch { return false; }
    }

    private static void LifestreamAbort()
    {
        try { Plugin.PluginInterface.GetIpcSubscriber<object>("Lifestream.Abort").InvokeAction(); Log.Warn("lifestream: aborted"); }
        catch (Exception ex) { Log.Debug($"lifestream: Abort failed: {ex.Message}"); }
    }

    /// <summary>One-line state dump for progress/diagnostic logging (framework thread).</summary>
    public static string Describe() =>
        $"loggedIn={LoggedIn()} name={CurrentName()} world={CurrentWorld()} territory={Territory()} ready={Ready()} lifestreamBusy={LifestreamBusy()} arBusy={ArBusy()}";

    /// <summary>
    /// Wait for Lifestream to go idle. If it stays busy for <paramref name="stall"/> with no visible progress
    /// (login state, name or territory unchanged) it is aborted and a TimeoutException is thrown.
    /// </summary>
    private static async Task WaitLifestreamIdle(string what, TimeSpan timeout, TimeSpan stall, CancellationToken ct)
    {
        var start = DateTime.UtcNow;
        var lastChange = DateTime.UtcNow;
        var lastLog = DateTime.UtcNow;
        (bool, string, uint) last = default;
        Log.Debug($"wait: lifestream idle ({what}), timeout {timeout.TotalSeconds:0}s, stall {stall.TotalSeconds:0}s");
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var (busy, key) = await Fw.Run(() => (LifestreamBusy(), (LoggedIn(), CurrentName(), Territory())));
            if (!busy)
            {
                Log.Debug($"wait done: lifestream idle ({what}) after {(DateTime.UtcNow - start).TotalSeconds:0.0}s");
                return;
            }

            if (key != last) { last = key; lastChange = DateTime.UtcNow; }
            if (DateTime.UtcNow - lastLog > TimeSpan.FromSeconds(10))
            {
                lastLog = DateTime.UtcNow;
                Log.Debug($"wait still: lifestream busy ({what}) {(DateTime.UtcNow - start).TotalSeconds:0}s, no change for {(DateTime.UtcNow - lastChange).TotalSeconds:0}s | {await Fw.Run(Describe)}");
            }

            if (DateTime.UtcNow - lastChange > stall)
            {
                Log.Warn($"lifestream stalled ({what}): no change for {stall.TotalSeconds:0}s | {await Fw.Run(Describe)}");
                await Fw.Run(LifestreamAbort);
                throw new TimeoutException($"Lifestream stalled ({what})");
            }

            if (DateTime.UtcNow - start > timeout)
            {
                Log.Warn($"lifestream timeout ({what})");
                await Fw.Run(LifestreamAbort);
                throw new TimeoutException($"Lifestream timeout ({what})");
            }

            await Task.Delay(500, ct);
        }
    }

    /// <summary>
    /// Wait until the character is ready and nothing else (Lifestream, AutoRetainer) is working, with the
    /// territory unchanged for <paramref name="stableMs"/>. Used after login before sending more commands.
    /// </summary>
    private static async Task WaitSettled(string what, int stableMs, CancellationToken ct)
    {
        var lastTerritory = 0u;
        var since = DateTime.UtcNow;
        await Fw.WaitUntil(() =>
        {
            var tt = Territory();
            if (tt != lastTerritory) { lastTerritory = tt; since = DateTime.UtcNow; }
            return Ready() && !LifestreamBusy() && !ArBusy() && (DateTime.UtcNow - since).TotalMilliseconds >= stableMs;
        }, TimeSpan.FromSeconds(90), $"settle ({what})", ct, 300, Describe);
    }

    /// <summary>
    /// Log into (name, homeWorld). Only the relog is requested here; the world visit is done afterwards,
    /// once the new character has settled, so Lifestream's travel does not collide with login-time tasks.
    /// </summary>
    public static async Task SwitchCharacter(string name, string homeWorld, CancellationToken ct)
    {
        Log.Info($"travel: switching to {name}@{homeWorld}");
        var rc = await Fw.Run(() =>
            Plugin.PluginInterface.GetIpcSubscriber<string, string, int>("Lifestream.ChangeCharacter").InvokeFunc(name, homeWorld));
        Log.Debug($"travel: Lifestream.ChangeCharacter returned {rc}");
        if (rc != 0) throw new InvalidOperationException($"Lifestream refused character change (code {rc})");

        await Task.Delay(2000, ct);
        await WaitLifestreamIdle($"relog as {name}", TimeSpan.FromMinutes(4), TimeSpan.FromSeconds(120), ct);
        await Fw.WaitUntil(() => Ready() && CurrentName() == name, TimeSpan.FromSeconds(90), $"logged in as {name}", ct, 300, Describe);
        await WaitSettled($"after login as {name}", 4000, ct);
        Log.Info($"travel: now {await Fw.Run(Describe)}");
    }

    /// <summary>
    /// Lifestream only hops straight away when the player stands within ~11 yalms of the city's main aetheryte; otherwise it
    /// teleports to the gateway first. When in the rendezvous city, walk to the aetheryte so the hop starts right there.
    /// Failures are only logged: Lifestream then does what it would have done anyway.
    /// </summary>
    /// <summary>
    /// Position of the city's main aetheryte, read from the loaded game object (the sheet has no position for it).
    /// Matches the aetheryte id first, otherwise the nearest object named "Aetheryte".
    /// </summary>
    private static Vector3? FindWorldAetheryte(Rendezvous city)
    {
        var all = Plugin.Objects.Where(o => o.ObjectKind == Dalamud.Game.ClientState.Objects.Enums.ObjectKind.Aetheryte).ToList();
        var byId = all.FirstOrDefault(o => o.BaseId == city.AetheryteId);
        if (byId != null) return byId.Position;
        var me = Plugin.ObjectsLocalPlayer()?.Position ?? Vector3.Zero;
        var named = all.Where(o => string.Equals(o.Name.TextValue, "aetheryte", StringComparison.OrdinalIgnoreCase))
            .OrderBy(o => Vector3.DistanceSquared(o.Position, me)).FirstOrDefault();
        if (named != null) return named.Position;
        return Cities.AetherytePosition(city);
    }

    public static async Task WalkToWorldAetheryte(Rendezvous city, CancellationToken ct)
    {
        try
        {
            if (await Fw.Run(Territory) != city.TerritoryId) { Log.Debug($"travel: not in {city.Name}, leaving the world hop to Lifestream"); return; }
            var ae = await Fw.Run(() => FindWorldAetheryte(city));
            if (ae == null) { Log.Warn($"travel: no aetheryte found in {city.Name}; leaving the world hop to Lifestream"); return; }
            Log.Debug($"travel: {city.Name} aetheryte at {ae}");
            var aePos = ae.Value;
            var before = await Fw.Run(() => Dist(aePos));
            if (before <= 8f) { Log.Debug($"travel: already {before:0.0}y from the {city.Name} aetheryte"); return; }
            Log.Info($"travel: walking to the {city.Name} aetheryte ({before:0.0}y) before the world hop");
            await Fw.Run(Dismount);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(60));
            try { await MoveNear(aePos, 5f, limit.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException("walk to the aetheryte took over 60s"); }
            var after = await Fw.Run(() => Dist(aePos));
            var objD = await Fw.Run(() => Plugin.Objects.Where(o => o.ObjectKind == Dalamud.Game.ClientState.Objects.Enums.ObjectKind.Aetheryte)
                .Select(o => Vector3.Distance(o.Position, Plugin.ObjectsLocalPlayer()!.Position)).DefaultIfEmpty(-1f).Min());
            Log.Debug($"travel: {after:0.0}y from the aetheryte position, nearest aetheryte object {objD:0.0}y");
            await Task.Delay(500, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            if (ct.IsCancellationRequested) throw;
            Log.Warn($"travel: could not walk to the aetheryte ({ex.Message}); Lifestream will handle the hop");
        }
    }

    public static async Task ChangeWorldIfNeeded(string world, CancellationToken ct, Rendezvous? city = null)
    {
        if (await Fw.Run(CurrentWorld) == world) { Log.Debug($"travel: already on {world}"); return; }
        for (var attempt = 1; ; attempt++)
        {
            Log.Info($"travel: world visit {await Fw.Run(CurrentWorld)} -> {world} (attempt {attempt})");
            await WaitSettled("before world visit", 3000, ct);
            if (city != null) await WalkToWorldAetheryte(city, ct);
            var ok = await Fw.Run(() => Plugin.PluginInterface.GetIpcSubscriber<string, bool>("Lifestream.ChangeWorld").InvokeFunc(world));
            Log.Debug($"travel: Lifestream.ChangeWorld returned {ok}");
            try
            {
                if (!ok) throw new InvalidOperationException("Lifestream.ChangeWorld refused");
                await Task.Delay(2000, ct);
                await WaitLifestreamIdle($"world visit to {world}", TimeSpan.FromMinutes(8), TimeSpan.FromSeconds(90), ct);
                await Fw.WaitUntil(() => Ready() && CurrentWorld() == world, TimeSpan.FromSeconds(90), $"on world {world}", ct, 300, Describe);
                await WaitSettled("after world visit", 2000, ct);
                return;
            }
            catch (Exception ex) when (attempt < 2 && ex is TimeoutException or InvalidOperationException)
            {
                Log.Warn($"travel: world visit attempt {attempt} failed ({ex.Message}); retrying once");
                await Task.Delay(3000, ct);
            }
        }
    }

    public static async Task TeleportTo(Rendezvous r, CancellationToken ct)
    {
        if (await Fw.Run(Territory) == r.TerritoryId) { Log.Debug($"travel: already in {r.Name}"); return; }
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            Log.Info($"travel: teleporting to {r.Name} (aetheryte {r.AetheryteId}), attempt {attempt}");
            var ok = await Fw.Run(() => Raw.Teleport(r.AetheryteId));
            Log.Debug($"travel: Telepo.Teleport returned {ok} | {await Fw.Run(Describe)}");
            if (ok)
            {
                // The cast (or the zone change) must start within 20s, otherwise the request was swallowed: try again.
                var started = true;
                try
                {
                    await Fw.WaitUntil(() => Plugin.Condition[ConditionFlag.Casting] || Plugin.Condition[ConditionFlag.BetweenAreas]
                                             || Plugin.Condition[ConditionFlag.BetweenAreas51] || Territory() == r.TerritoryId,
                        TimeSpan.FromSeconds(attempt == 1 ? 6 : 20), "teleport to start", ct, 250, Describe);
                }
                catch (TimeoutException)
                {
                    started = false;
                    Log.Warn($"travel: teleport did not start in time ({await Fw.Run(Describe)}); retrying");
                }

                if (!started) continue;
                await Fw.WaitUntil(() => Ready() && Territory() == r.TerritoryId, TimeSpan.FromSeconds(60), $"arrive in {r.Name}", ct, 500, Describe);
                await Task.Delay(1000, ct);
                return;
            }

            else
            {
                Log.Warn($"travel: teleport request refused ({await Fw.Run(Describe)})");
                await Task.Delay(3000, ct);
            }
        }

        throw new InvalidOperationException($"teleport to {r.Name} never started ({await Fw.Run(Describe)})");
    }

    public static async Task MoveNear(Vector3 target, float tolerance, CancellationToken ct)
    {
        Log.Info($"travel: moving near {target} (tol {tolerance})");
        await Fw.WaitUntil(() => Nav.Available, TimeSpan.FromSeconds(60), "vnavmesh ready", ct, 500);
        if (!await Fw.Run(() => Nav.MoveCloseTo(target, tolerance))) throw new InvalidOperationException("vnavmesh could not path");
        await Task.Delay(500, ct);
        await Fw.WaitUntil(() => !Nav.Busy || Dist(target) <= tolerance, TimeSpan.FromSeconds(90), "reach rendezvous", ct, 300);
        await Fw.Run(Nav.Stop);
        Log.Debug($"travel: arrived, distance {await Fw.Run(() => Dist(target)):0.0}");
    }

    /// <summary>Snap a random pick to the navmesh; tries a few picks (wedge first, then the fallback), then uses the last raw one.</summary>
    private static async Task<Vector3> PickWalkable(Func<Vector3> pick, Func<Vector3>? fallback = null)
    {
        var p = pick();
        for (var i = 0; i < 6; i++)
        {
            p = pick();
            var snapped = await Fw.Run(() => Nav.NearestPoint(p, 2f, 4f));
            if (snapped is { } s) return s;
        }

        if (fallback != null)
        {
            Log.Debug("meet: no walkable point on the approach side, trying the whole circle");
            for (var i = 0; i < 6; i++)
            {
                p = fallback();
                var snapped = await Fw.Run(() => Nav.NearestPoint(p, 2f, 4f));
                if (snapped is { } s) return s;
            }
        }

        Log.Warn($"meet: no walkable point found near {p}; using it unsnapped");
        return p;
    }

    /// <summary>
    /// Walk to this exact point and stop there. With a <paramref name="partner"/>, getting stuck (or timing out) while
    /// already within <paramref name="partnerRange"/> of them counts as arrived. A stuck walk is restarted once.
    /// </summary>
    public static async Task MoveToExact(Vector3 target, CancellationToken ct, Vector3? partner = null, float partnerRange = 0f)
    {
        await Fw.WaitUntil(() => Nav.Available, TimeSpan.FromSeconds(60), "vnavmesh ready", ct, 500);
        var restarts = 0;
        if (!await Fw.Run(() => Nav.MoveTo(target))) throw new InvalidOperationException("vnavmesh could not path");
        await Task.Delay(500, ct);
        var started = DateTime.UtcNow;
        var lastLog = started;
        var lastMove = started;
        var lastPos = await Fw.Run(() => Plugin.ObjectsLocalPlayer()?.Position ?? Vector3.Zero);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(300, ct);
            var (busy, pos) = await Fw.Run(() => (Nav.Busy, Plugin.ObjectsLocalPlayer()?.Position ?? Vector3.Zero));
            var dTarget = Vector3.Distance(pos, target);
            var dPartner = partner is { } pp ? Vector3.Distance(pos, pp) : -1f;
            if (!busy || dTarget <= 0.7f) break;
            var now = DateTime.UtcNow;
            if (Vector3.Distance(pos, lastPos) > 0.3f) { lastPos = pos; lastMove = now; }
            if (now - lastLog > TimeSpan.FromSeconds(10))
            {
                lastLog = now;
                Log.Debug($"travel: walking to the meeting point: {dTarget:0.0}y to go, {(partner != null ? $"{dPartner:0.0}y from the partner, " : "")}busy={busy}, still for {(now - lastMove).TotalSeconds:0}s");
            }

            var stuck = now - lastMove > TimeSpan.FromSeconds(5);
            var timedOut = now - started > TimeSpan.FromSeconds(45);
            if (!stuck && !timedOut) continue;
            var inRange = partner != null && dPartner >= 0 && dPartner <= partnerRange;
            if (inRange)
            {
                Log.Info($"travel: {(stuck ? "stuck" : "slow")} {dTarget:0.0}y from the meeting point but {dPartner:0.0}y from the partner (in trade range): counting as arrived");
                break;
            }

            if (stuck && restarts < 2)
            {
                restarts++;
                Log.Warn($"travel: stuck {dTarget:0.0}y from the meeting point for 5s; restarting the walk ({restarts}/2)");
                await Fw.Run(Nav.Stop);
                await Task.Delay(500, ct);
                if (!await Fw.Run(() => Nav.MoveTo(target))) throw new InvalidOperationException("vnavmesh could not path");
                lastMove = DateTime.UtcNow;
                lastPos = pos;
                continue;
            }

            await Fw.Run(Nav.Stop);
            throw new TimeoutException($"reach meeting point ({dTarget:0.0}y short, {(partner != null ? $"{dPartner:0.0}y from the partner" : "no partner")})");
        }

        await Fw.Run(Nav.Stop);
        Log.Debug($"travel: arrived, {await Fw.Run(() => Dist(target)):0.0}y from the point");
    }

    private static readonly Random Rng = new();

    private static async Task<Vector3> MyPosition() => await Fw.Run(() => Plugin.ObjectsLocalPlayer()?.Position ?? Vector3.Zero);

    /// <summary>First to arrive: stand at a random point within <paramref name="radius"/> of the meeting spot, on the side we came from.</summary>
    public static async Task MoveToRandomNear(Vector3 spot, float radius, CancellationToken ct)
    {
        var from = await MyPosition();
        var p = await PickWalkable(() => MeetingPoints.InWedge(spot, from, 0f, radius, MeetingPoints.ApproachArc, Rng), () => MeetingPoints.InCircle(spot, radius, Rng));
        Log.Info($"meet: first to arrive, random point {p} ({Vector3.Distance(p, spot):0.0}y from the spot, approach side)");
        await MoveToExact(p, ct);
    }

    /// <summary>Second to arrive: stand at a random point near the partner on the side we came from, in trade range but never on top of them.</summary>
    public static async Task PlaceAround(Vector3 partner, float tradeDistance, CancellationToken ct)
    {
        var (min, max) = MeetingPoints.SeparationFor(tradeDistance);
        var from = await MyPosition();
        var p = await PickWalkable(() => MeetingPoints.InWedge(partner, from, min, max, MeetingPoints.ApproachArc, Rng), () => MeetingPoints.InRing(partner, min, max, Rng));
        Log.Info($"meet: placing {Vector3.Distance(p, partner):0.0}y from the partner (ring {min:0.0}-{max:0.0}y, approach side)");
        await MoveToExact(p, ct, partner, tradeDistance);
    }

    public static void Dismount()
    {
        if (!Plugin.Condition[ConditionFlag.Mounted]) return;
        Log.Debug("travel: dismounting");
        Raw.Dismount();
    }

    private static Dictionary<string, string>? dcByWorld;

    /// <summary>Data center name for a world name (empty if unknown).</summary>
    public static string DataCenterOf(string world)
    {
        if (string.IsNullOrEmpty(world)) return "";
        if (dcByWorld == null)
        {
            dcByWorld = [];
            foreach (var w in Plugin.Data.GetExcelSheet<World>())
            {
                var name = w.Name.ExtractText();
                if (name.Length > 0 && w.DataCenter.IsValid) dcByWorld[name] = w.DataCenter.Value.Name.ExtractText();
            }

            Log.Debug($"travel: indexed {dcByWorld.Count} worlds for data center lookup");
        }

        return dcByWorld.GetValueOrDefault(world, "");
    }

    public static float Dist(Vector3 p) => Plugin.ObjectsLocalPlayer() is { } lp ? Vector3.Distance(lp.Position, p) : float.MaxValue;
}

internal static unsafe class Raw
{
    public static bool Teleport(uint aetheryteId) => Telepo.Instance()->Teleport(aetheryteId, 0);
    public static void Dismount() => ActionManager.Instance()->UseAction(ActionType.GeneralAction, 23);
}
