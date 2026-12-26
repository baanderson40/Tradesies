using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Tradesies.Logic;

namespace Tradesies.Tests;

/// <summary>Fake time: Delay returns at once and moves the clock, ticking the fake world.</summary>
public sealed class FakeClock : IClock
{
    public DateTime Now { get; private set; } = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
    public int Ticks { get; private set; }
    public event Action<TimeSpan>? Tick;
    public Action<int>? OnTickCount;

    public DateTime UtcNow => Now;

    public Task Delay(TimeSpan span, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Now += span;
        Ticks++;
        Tick?.Invoke(span);
        OnTickCount?.Invoke(Ticks);
        return Task.CompletedTask;
    }
}

public sealed class InlineThread : IGameThread
{
    public Task<T> Run<T>(Func<T> f) => Task.FromResult(f());
}

public sealed class FakeRoute(FakeNav owner, Vector3 target, float arriveWithin) : INavRoute
{
    public readonly TaskCompletionSource Tcs = new();
    public Vector3 Target { get; } = target;
    public float ArriveWithin { get; } = arriveWithin;
    public bool CancelRequested { get; set; }
    public TimeSpan UnwindIn { get; set; }
    public Task Completion => Tcs.Task;
    public bool IsCompleted => Tcs.Task.IsCompleted;

    public Task CancelAsync()
    {
        owner.Stops++;
        CancelRequested = true;
        UnwindIn = owner.UnwindDelay;
        if (UnwindIn <= TimeSpan.Zero) Tcs.TrySetCanceled();
        return Task.CompletedTask;
    }
}

/// <summary>A navigator in a flat world. Walks at <see cref="Speed"/> y/s, can be stuck, can reject starts as Busy like MappingTheRealm's route queue.</summary>
public sealed class FakeNav : INavigator
{
    private readonly FakeClock clock;
    public Vector3 Pos { get; set; }
    public float Speed { get; set; } = 6f;
    public bool Stuck { get; set; }

    /// <summary>How long a cancelled route takes to leave the queue.</summary>
    public TimeSpan UnwindDelay { get; set; }

    public int Starts { get; private set; }
    public int Stops { get; set; }
    public int BusyFaults { get; private set; }
    public int FailStartsWithBusy { get; set; }
    public Exception? ThrowOnStart { get; set; }
    public Exception? FaultAfterStart { get; set; }
    public FakeRoute? Active { get; private set; }
    public readonly List<FakeRoute> All = [];

    public FakeNav(FakeClock clock)
    {
        this.clock = clock;
        clock.Tick += OnTick;
    }

    public INavRoute StartMoveNear(Vector3 target, float range) => Begin(target, Math.Max(0.3f, range));

    public INavRoute StartMoveTo(Vector3 target) => Begin(target, 0.3f);

    private FakeRoute Begin(Vector3 target, float within)
    {
        Starts++;
        if (ThrowOnStart != null) throw ThrowOnStart;
        var r = new FakeRoute(this, target, within);
        All.Add(r);
        if (FailStartsWithBusy > 0 || (Active is { IsCompleted: false }))
        {
            if (FailStartsWithBusy > 0) FailStartsWithBusy--;
            BusyFaults++;
            r.Tcs.TrySetException(new NavException(NavException.Busy, "Busy: a route is already queued"));
            return r;
        }

        if (FaultAfterStart != null) { r.Tcs.TrySetException(FaultAfterStart); return r; }
        Active = r;
        return r;
    }

    public Vector3? NearestPoint(Vector3 p, float halfExtentXZ, float halfExtentY) => p;

    private void OnTick(TimeSpan dt)
    {
        var r = Active;
        if (r == null || r.IsCompleted) return;
        if (r.CancelRequested)
        {
            r.UnwindIn -= dt;
            if (r.UnwindIn <= TimeSpan.Zero) r.Tcs.TrySetCanceled();
            return;
        }

        if (Stuck) return;
        var to = r.Target - Pos;
        var dist = to.Length();
        var step = Speed * (float)dt.TotalSeconds;
        Pos = dist <= step ? r.Target : Pos + to / dist * step;
        if (Vector3.Distance(Pos, r.Target) <= r.ArriveWithin) r.Tcs.TrySetResult();
    }
}
