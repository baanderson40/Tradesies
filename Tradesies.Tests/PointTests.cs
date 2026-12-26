using System;
using System.Numerics;
using Tradesies.Logic;
using Xunit;

namespace Tradesies.Tests;

public class PointTests
{
    [Fact]
    public void CirclePointsStayInsideTheRadius()
    {
        var rng = new Random(1);
        var c = new Vector3(10, 2, -5);
        for (var i = 0; i < 500; i++)
        {
            var p = MeetingPoints.InCircle(c, 5f, rng);
            Assert.True(Vector3.Distance(p, c) <= 5.001f);
            Assert.Equal(c.Y, p.Y);
        }
    }

    [Fact]
    public void RingPointsKeepTheSeparationAndStayInTradeRange()
    {
        var rng = new Random(2);
        var c = Vector3.Zero;
        var (min, max) = MeetingPoints.SeparationFor(3f);
        Assert.Equal(1.5f, min);
        Assert.Equal(2.5f, max);
        for (var i = 0; i < 500; i++)
        {
            var d = Vector3.Distance(MeetingPoints.InRing(c, min, max, rng), c);
            Assert.InRange(d, min - 0.001f, max + 0.001f);
        }
    }

    [Fact]
    public void TinyTradeDistanceStillGivesAValidRing()
    {
        var (min, max) = MeetingPoints.SeparationFor(1.2f);
        Assert.True(min > 0 && min < max);
    }

    [Fact]
    public void WedgePointsStayOnTheApproachSideAndInRange()
    {
        var rng = new Random(3);
        var c = new Vector3(10, 2, 10);
        var from = new Vector3(10, 2, 20); // coming from +Z
        for (var i = 0; i < 1000; i++)
        {
            var p = MeetingPoints.InWedge(c, from, 1.5f, 2.5f, 145f, rng);
            var d = Vector3.Distance(p, c);
            Assert.InRange(d, 1.499f, 2.501f);
            var angle = Math.Abs(Math.Atan2(p.X - c.X, p.Z - c.Z) * 180 / Math.PI); // 0 = straight toward "from"
            Assert.True(angle <= 72.51, $"angle {angle}");
            Assert.True(p.Z > c.Z); // never behind the centre
        }
    }

    [Fact]
    public void WedgeWithoutADirectionFallsBackToTheRing()
    {
        var rng = new Random(4);
        var p = MeetingPoints.InWedge(Vector3.Zero, Vector3.Zero, 1f, 2f, 145f, rng);
        Assert.InRange(Vector3.Distance(p, Vector3.Zero), 0.999f, 2.001f);
    }

    [Fact]
    public void WedgeCoversBothSidesOfTheApproachDirection()
    {
        var rng = new Random(5);
        var left = 0;
        var right = 0;
        for (var i = 0; i < 500; i++)
        {
            var p = MeetingPoints.InWedge(Vector3.Zero, new Vector3(0, 0, 10), 1f, 2f, 145f, rng);
            if (p.X < 0) left++; else right++;
        }

        Assert.True(left > 100 && right > 100);
    }
}
