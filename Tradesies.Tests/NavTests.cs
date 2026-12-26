using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Tradesies.Logic;
using Xunit;

namespace Tradesies.Tests;

public class NavTests
{
    private sealed class Rig
    {
        public readonly FakeClock Clock = new();
        public readonly FakeNav Nav;
        public readonly WalkController Walk;
        public readonly List<string> Warns = [];
        public readonly List<string> Infos = [];

        public Rig()
        {
            Nav = new FakeNav(Clock);
            Walk = new WalkController(Nav, new InlineThread(), () => Nav.Pos, Clock, new NavLog(Infos.Add, _ => { }, Warns.Add));
        }
    }

    private static readonly Vector3 Far = new(40, 0, 0);

    // ---- exact walks

    [Fact]
    public async Task Exact_ArrivesAndLeavesNothingRunning()
    {
        var r = new Rig();
        await r.Walk.MoveToExactAsync(new Vector3(10, 0, 0), CancellationToken.None);
        Assert.True(Vector3.Distance(r.Nav.Pos, new Vector3(10, 0, 0)) <= 0.7f);
        Assert.Equal(1, r.Nav.Starts);
        Assert.True(r.Nav.Active!.IsCompleted);
    }

    [Fact]
    public async Task Exact_StuckRestartsTwiceThenFails_NeverStartingBeforeTheOldRouteLeft()
    {
        var r = new Rig { };
        r.Nav.Stuck = true;
        r.Nav.UnwindDelay = TimeSpan.FromSeconds(1);
        await Assert.ThrowsAsync<TimeoutException>(() => r.Walk.MoveToExactAsync(Far, CancellationToken.None));
        Assert.Equal(1 + WalkController.MaxStuckRestarts, r.Nav.Starts);
        Assert.Equal(0, r.Nav.BusyFaults);
        Assert.True(r.Nav.Stops >= WalkController.MaxStuckRestarts);
        Assert.Equal(2, r.Warns.Count(w => w.Contains("restarting the walk")));
    }

    [Fact]
    public async Task Exact_StuckInsideTradeRangeOfThePartnerCountsAsArrived()
    {
        var r = new Rig();
        r.Nav.Stuck = true;
        var partner = new Vector3(4, 0, 0);
        await r.Walk.MoveToExactAsync(Far, CancellationToken.None, partner, 5f);
        Assert.Equal(1, r.Nav.Starts);
        Assert.Contains(r.Infos, i => i.Contains("counting as arrived"));
    }

    [Fact]
    public async Task Exact_StuckOutsideTradeRangeIsNotArrived()
    {
        var r = new Rig();
        r.Nav.Stuck = true;
        await Assert.ThrowsAsync<TimeoutException>(() => r.Walk.MoveToExactAsync(Far, CancellationToken.None, new Vector3(-30, 0, 0), 3f));
    }

    [Fact]
    public async Task Exact_SlowWalkTimesOutAfter45s()
    {
        var r = new Rig();
        r.Nav.Speed = 1.5f;
        var start = r.Clock.Now;
        await Assert.ThrowsAsync<TimeoutException>(() => r.Walk.MoveToExactAsync(new Vector3(500, 0, 0), CancellationToken.None));
        Assert.InRange((r.Clock.Now - start).TotalSeconds, 45, 47);
    }

    [Fact]
    public async Task Exact_BusyAtStartIsRetried()
    {
        var r = new Rig();
        r.Nav.FailStartsWithBusy = 2;
        await r.Walk.MoveToExactAsync(new Vector3(10, 0, 0), CancellationToken.None);
        Assert.Equal(3, r.Nav.Starts);
        Assert.True(Vector3.Distance(r.Nav.Pos, new Vector3(10, 0, 0)) <= 0.7f);
    }

    [Fact]
    public async Task Exact_BusyForeverGivesUpWithTheBusyCode()
    {
        var r = new Rig();
        r.Nav.FailStartsWithBusy = 99;
        var ex = await Assert.ThrowsAsync<NavException>(() => r.Walk.MoveToExactAsync(Far, CancellationToken.None));
        Assert.Equal(NavException.Busy, ex.Code);
        Assert.Equal(1 + WalkController.MaxBusyRetries, r.Nav.Starts);
    }

    [Fact]
    public async Task Exact_SlowUnwindAfterAStuckRestartIsRetriedAsBusy()
    {
        var r = new Rig();
        r.Nav.Stuck = true;
        r.Nav.UnwindDelay = TimeSpan.FromSeconds(10); // longer than the 3s grace: the next start is rejected as Busy
        await Assert.ThrowsAnyAsync<Exception>(() => r.Walk.MoveToExactAsync(Far, CancellationToken.None));
        Assert.True(r.Nav.BusyFaults >= 1);
    }

    [Fact]
    public async Task Exact_FailedRouteThrowsNavExceptionWithItsCode()
    {
        var r = new Rig();
        r.Nav.FaultAfterStart = new NavException("NoPath", "no path");
        var ex = await Assert.ThrowsAsync<NavException>(() => r.Walk.MoveToExactAsync(Far, CancellationToken.None));
        Assert.Equal("NoPath", ex.Code);
        Assert.IsAssignableFrom<InvalidOperationException>(ex);
    }

    [Fact]
    public async Task Exact_StartThatThrowsBecomesStartFailed()
    {
        var r = new Rig();
        r.Nav.ThrowOnStart = new Exception("ipc gone");
        var ex = await Assert.ThrowsAsync<NavException>(() => r.Walk.MoveToExactAsync(Far, CancellationToken.None));
        Assert.Equal(NavException.StartFailed, ex.Code);
        Assert.Contains("ipc gone", ex.Message);
    }

    [Fact]
    public async Task Exact_CancellingTheTokenStopsTheRoute()
    {
        var r = new Rig();
        r.Nav.Speed = 1f;
        using var cts = new CancellationTokenSource();
        r.Clock.OnTickCount = n => { if (n == 6) cts.Cancel(); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => r.Walk.MoveToExactAsync(Far, cts.Token));
        Assert.True(r.Nav.Stops >= 1);
        Assert.True(r.Nav.Active!.IsCompleted);
    }

    // ---- near walks

    [Fact]
    public async Task Near_StopsAsSoonAsWithinTolerance()
    {
        var r = new Rig();
        r.Nav.Speed = 2f;
        await r.Walk.MoveNearAsync(Far, 5f, CancellationToken.None);
        Assert.True(Vector3.Distance(r.Nav.Pos, Far) <= 5.3f);
        Assert.True(r.Nav.Active!.IsCompleted);
    }

    [Fact]
    public async Task Near_RouteFinishingEndsTheWalk()
    {
        var r = new Rig();
        await r.Walk.MoveNearAsync(new Vector3(3, 0, 0), 5f, CancellationToken.None);
        Assert.Equal(1, r.Nav.Starts);
    }

    [Fact]
    public async Task Near_TimesOutAfter90s()
    {
        var r = new Rig();
        r.Nav.Stuck = true;
        var start = r.Clock.Now;
        await Assert.ThrowsAsync<TimeoutException>(() => r.Walk.MoveNearAsync(Far, 5f, CancellationToken.None));
        Assert.InRange((r.Clock.Now - start).TotalSeconds, 90, 95);
        Assert.True(r.Nav.Stops >= 1);
    }

    [Fact]
    public async Task Near_FailedRouteThrows()
    {
        var r = new Rig();
        r.Nav.FaultAfterStart = new NavException("NoPath", "no path");
        var ex = await Assert.ThrowsAsync<NavException>(() => r.Walk.MoveNearAsync(Far, 5f, CancellationToken.None));
        Assert.Equal("NoPath", ex.Code);
    }

    [Fact]
    public async Task Near_BusyIsRetried()
    {
        var r = new Rig();
        r.Nav.FailStartsWithBusy = 1;
        await r.Walk.MoveNearAsync(new Vector3(20, 0, 0), 2f, CancellationToken.None);
        Assert.Equal(2, r.Nav.Starts);
    }

    // ---- readiness

    [Theory]
    [InlineData(false, 1, true, NavState.Missing)]
    [InlineData(true, 0, true, NavState.Missing)]
    [InlineData(true, 1, false, NavState.NotReady)]
    public void Readiness_PluginStates(bool installed, int version, bool ready, NavState expected)
    {
        var s = NavReadiness.Evaluate(installed, version, ready, new MeshInfo(129, true, false, 1f), 129);
        Assert.Equal(expected, s.State);
        Assert.False(s.Ready);
    }

    [Fact]
    public void Readiness_MeshStates()
    {
        Assert.Equal(NavState.NotReady, NavReadiness.Evaluate(true, 1, true, null, 129).State);
        Assert.Equal(NavState.NotReady, NavReadiness.Evaluate(true, 1, true, new MeshInfo(130, true, false, 1f), 129).State);
        var building = NavReadiness.Evaluate(true, 1, true, new MeshInfo(129, false, true, 0.4f), 129);
        Assert.Equal(NavState.Building, building.State);
        Assert.Contains("40%", building.Text);
        Assert.Equal(NavState.Building, NavReadiness.Evaluate(true, 1, true, new MeshInfo(129, false, false, 1f), 129).State);
        var ok = NavReadiness.Evaluate(true, 1, true, new MeshInfo(129, true, false, 1f), 129);
        Assert.True(ok.Ready);
        Assert.True(ok.Installed);
    }

    // ---- options

    [Fact]
    public void WalkOptions_AreOnFootAndStayInTheZone()
    {
        var o = NavOptions.Walk;
        Assert.True(o.ReplaceOwnRoute);
        Assert.True(o.StayInZone);
        Assert.False(o.UseMount);
        Assert.False(o.UseFlight);
        Assert.False(o.UseSprint);
        Assert.False(o.UseAetherytes);
        Assert.False(o.UseAethernet);
        Assert.False(o.UseWarps);
        Assert.False(o.UseChocoboPorter);
    }

    [Fact]
    public void WalkOptions_SurviveTheJsonRoundTripTheIpcUses()
    {
        var json = JsonConvert.SerializeObject(NavOptions.Walk);
        Assert.Contains("\"ReplaceOwnRoute\":true", json);
        Assert.Contains("\"UseMount\":false", json);
        var back = JsonConvert.DeserializeObject<MovementOptions>(json)!;
        Assert.Equal(NavOptions.Walk, back);
    }

    // ---- snapping

    [Fact]
    public async Task Snap_UsesTheFirstSnappablePick()
    {
        var calls = 0;
        var p = await WalkableSnap.PickWalkable(() => new Vector3(1, 0, 0), null, _ => Task.FromResult<Vector3?>(++calls == 3 ? new Vector3(9, 9, 9) : null), NavLog.None);
        Assert.Equal(new Vector3(9, 9, 9), p);
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task Snap_FallsBackToTheWholeCircle()
    {
        var wedge = new Vector3(1, 0, 0);
        var circle = new Vector3(2, 0, 0);
        var p = await WalkableSnap.PickWalkable(() => wedge, () => circle, q => Task.FromResult<Vector3?>(q == circle ? q : null), NavLog.None);
        Assert.Equal(circle, p);
    }

    [Fact]
    public async Task Snap_UsesTheRawPointWhenNothingSnaps()
    {
        var warns = new List<string>();
        var calls = 0;
        var p = await WalkableSnap.PickWalkable(() => new Vector3(1, 0, 0), () => new Vector3(2, 0, 0),
            _ => { calls++; return Task.FromResult<Vector3?>(null); }, new NavLog(_ => { }, _ => { }, warns.Add));
        Assert.Equal(new Vector3(2, 0, 0), p);
        Assert.Equal(12, calls);
        Assert.Single(warns);
    }
}

public class LoginLockWaitTests
{
    private static readonly IReadOnlyList<string> Locked = ["OccupiedInCutSceneEvent(35)", "Unknown22"];
    private static readonly IReadOnlyList<string> Free = [];

    [Fact]
    public async Task NotLockedReturnsAtOnceWithoutWaiting()
    {
        var clock = new FakeClock();
        Assert.True(await LoginLockWait.WaitAsync(() => Task.FromResult(Free), clock, NavLog.None, CancellationToken.None));
        Assert.Equal(0, clock.Ticks);
    }

    [Fact]
    public async Task WaitsUntilTheAnimationEnds()
    {
        var clock = new FakeClock();
        var start = clock.Now;
        var infos = new List<string>();
        var ok = await LoginLockWait.WaitAsync(() => Task.FromResult((clock.Now - start).TotalSeconds >= 14 ? Free : Locked),
            clock, new NavLog(infos.Add, _ => { }, _ => { }), CancellationToken.None);
        Assert.True(ok);
        Assert.InRange((clock.Now - start).TotalSeconds, 14, 14.5);
        Assert.Contains(infos, i => i.Contains("OccupiedInCutSceneEvent(35)") && i.Contains("Unknown22"));
        Assert.Contains(infos, i => i.Contains("cleared after"));
    }

    [Fact]
    public async Task GivesUpAtTheCapWithoutThrowing()
    {
        var clock = new FakeClock();
        var start = clock.Now;
        var warns = new List<string>();
        var ok = await LoginLockWait.WaitAsync(() => Task.FromResult(Locked), clock, new NavLog(_ => { }, _ => { }, warns.Add), CancellationToken.None);
        Assert.False(ok);
        Assert.InRange((clock.Now - start).TotalSeconds, 60, 60.5);
        Assert.Single(warns);
    }

    [Fact]
    public async Task CancellationStopsTheWait()
    {
        var clock = new FakeClock();
        using var cts = new CancellationTokenSource();
        clock.OnTickCount = n => { if (n == 4) cts.Cancel(); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LoginLockWait.WaitAsync(() => Task.FromResult(Locked), clock, NavLog.None, cts.Token));
    }
}

public class NavReadyWaitTests
{
    private static NavStatus Building(float p) => new(NavState.Building, $"building {p:0%}", p);
    private static readonly NavStatus Ready = new(NavState.Ready, "ready");

    [Fact]
    public async Task ReturnsAtOnceWhenReady()
    {
        var clock = new FakeClock();
        await NavReadyWait.WaitAsync(() => Task.FromResult(Ready), clock, NavLog.None, CancellationToken.None);
        Assert.Equal(0, clock.Ticks);
    }

    [Fact]
    public async Task KeepsWaitingThroughALongBuildThatMakesProgress()
    {
        var clock = new FakeClock();
        var start = clock.Now;
        // 4 minutes of building, progress moving every few seconds, then ready.
        await NavReadyWait.WaitAsync(() =>
        {
            var secs = (clock.Now - start).TotalSeconds;
            return Task.FromResult(secs >= 240 ? Ready : Building((float)(secs / 240)));
        }, clock, NavLog.None, CancellationToken.None);
        Assert.True((clock.Now - start).TotalSeconds >= 240);
    }

    [Fact]
    public async Task GivesUpWhenNothingIsBuildingAndNothingChanges()
    {
        var clock = new FakeClock();
        var start = clock.Now;
        var warns = new List<string>();
        await Assert.ThrowsAsync<TimeoutException>(() =>
            NavReadyWait.WaitAsync(() => Task.FromResult(new NavStatus(NavState.NotReady, "zoning")), clock, new NavLog(_ => { }, _ => { }, warns.Add), CancellationToken.None));
        Assert.InRange((clock.Now - start).TotalSeconds, 60, 62);
        Assert.Single(warns);
    }

    [Fact]
    public async Task ABuildSittingAtZeroForTwoMinutesIsNotAStall()
    {
        var clock = new FakeClock();
        var start = clock.Now;
        await NavReadyWait.WaitAsync(() =>
        {
            var secs = (clock.Now - start).TotalSeconds;
            return Task.FromResult(secs >= 120 ? Ready : Building(0f));
        }, clock, NavLog.None, CancellationToken.None);
        Assert.True((clock.Now - start).TotalSeconds >= 120);
    }

    [Fact]
    public async Task ABuildStuckForOverThreeMinutesGivesUp()
    {
        var clock = new FakeClock();
        var start = clock.Now;
        var warns = new List<string>();
        await Assert.ThrowsAsync<TimeoutException>(() =>
            NavReadyWait.WaitAsync(() => Task.FromResult(Building(0.5f)), clock, new NavLog(_ => { }, _ => { }, warns.Add), CancellationToken.None));
        Assert.InRange((clock.Now - start).TotalSeconds, 180, 182);
        Assert.Single(warns);
    }

    [Fact]
    public async Task GivesUpAfterTheOverallCapEvenWithProgress()
    {
        var clock = new FakeClock();
        var start = clock.Now;
        await Assert.ThrowsAsync<TimeoutException>(() =>
            NavReadyWait.WaitAsync(() => Task.FromResult(Building((float)((clock.Now - start).TotalSeconds % 100) / 100f)), clock, NavLog.None, CancellationToken.None,
                cap: TimeSpan.FromMinutes(3)));
        Assert.InRange((clock.Now - start).TotalMinutes, 3, 3.1);
    }

    [Fact]
    public async Task StatusChangeFromZoningToBuildingResetsTheStallTimer()
    {
        var clock = new FakeClock();
        var start = clock.Now;
        await NavReadyWait.WaitAsync(() =>
        {
            var secs = (clock.Now - start).TotalSeconds;
            if (secs < 50) return Task.FromResult(new NavStatus(NavState.NotReady, "zoning"));
            if (secs < 100) return Task.FromResult(Building(0.1f));
            return Task.FromResult(Ready);
        }, clock, NavLog.None, CancellationToken.None);
    }

    [Fact]
    public async Task LogsProgressAtInfoLevelAndTheFinalTime()
    {
        var clock = new FakeClock();
        var start = clock.Now;
        var infos = new List<string>();
        var reports = new List<string?>();
        await NavReadyWait.WaitAsync(() =>
        {
            var secs = (clock.Now - start).TotalSeconds;
            return Task.FromResult(secs >= 60 ? Ready : Building((float)(secs / 60)));
        }, clock, new NavLog(infos.Add, _ => { }, _ => { }), CancellationToken.None, report: reports.Add);
        Assert.Contains("waiting for it to be ready", infos[0]);
        Assert.True(infos.Count >= 5, "progress lines expected");
        Assert.Matches(@"navigation: building \d+%", infos[1]);
        Assert.Matches(@"navigation: ready after 6\d?s", infos[^1]);
        Assert.Contains(reports, r => r != null);
        Assert.Null(reports[^1]); // cleared when the wait ends
    }

    [Fact]
    public async Task ClearsTheReportedTextWhenItGivesUp()
    {
        var clock = new FakeClock();
        string? last = "x";
        await Assert.ThrowsAsync<TimeoutException>(() =>
            NavReadyWait.WaitAsync(() => Task.FromResult(Building(0.1f)), clock, NavLog.None, CancellationToken.None, report: t => last = t,
                buildStall: TimeSpan.FromSeconds(30)));
        Assert.Null(last);
    }

    [Fact]
    public async Task CancellationStopsTheWait()
    {
        var clock = new FakeClock();
        using var cts = new CancellationTokenSource();
        clock.OnTickCount = n => { if (n == 3) cts.Cancel(); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            NavReadyWait.WaitAsync(() => Task.FromResult(Building(0.2f)), clock, NavLog.None, cts.Token));
    }
}
