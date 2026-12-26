using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Tradesies.Logic;
using Tradesies.Net;
using Xunit;

namespace Tradesies.Tests;

public class NetTests
{
    [Fact]
    public void Message_RoundTripsThroughJson()
    {
        var m = new Message
        {
            Type = MsgType.Setup, MuleWorld = "Twintania", City = "Limsa", Pass = 2, Cids = [11UL, 22UL], AskGil = 77,
            Gil = 123, Entries = [new WantEntry { Id = 5, Hq = true, Count = 9 }],
        };
        var back = Message.FromJson(m.ToJson())!;
        Assert.Equal(MsgType.Setup, back.Type);
        Assert.Equal(2, back.Pass);
        Assert.Equal(new ulong[] { 11, 22 }, back.Cids.ToArray());
        Assert.Equal(77u, back.AskGil);
        Assert.Equal(9u, back.Entries[0].Count);
        Assert.True(back.Entries[0].Hq);
    }

    [Fact]
    public void HelloCarriesTheAltsRunSettings()
    {
        var m = new Message
        {
            Type = MsgType.Hello, Name = "Alt One", City = "Gridania", Tolerance = 4.5f, TradeDistance = 2.5f,
            Mode = MeetingMode.MuleVisitsAlts, DryRun = true, MaxPasses = 4, BagReserve = 3,
        };
        var back = Message.FromJson(m.ToJson())!;
        Assert.Equal(MsgType.Hello, back.Type);
        Assert.Equal("Gridania", back.City);
        Assert.Equal(4.5f, back.Tolerance);
        Assert.Equal(2.5f, back.TradeDistance);
        Assert.Equal(MeetingMode.MuleVisitsAlts, back.Mode);
        Assert.True(back.DryRun);
        Assert.Equal(4, back.MaxPasses);
        Assert.Equal(3, back.BagReserve);
    }

    [Fact]
    public void HelloCarriesThePlanList()
    {
        var m = new Message
        {
            Type = MsgType.Hello,
            Plans = [new PlanSummary { Name = "Par gil", Mode = PlanMode.Par, Lines = [new WantEntry { Id = 1, Count = 5, Keep = 2, Max = 9 }] },
                     new PlanSummary { Name = "Give", Mode = PlanMode.Give }],
        };
        var back = Message.FromJson(m.ToJson())!;
        Assert.Equal(2, back.Plans.Count);
        Assert.Equal("Par gil", back.Plans[0].Name);
        Assert.Equal(PlanMode.Par, back.Plans[0].Mode);
        Assert.Equal(9u, back.Plans[0].Lines[0].Max);
        Assert.Equal(PlanMode.Give, back.Plans[1].Mode);
    }

    static (TcpListener, int) Listen()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return (l, ((IPEndPoint)l.LocalEndpoint).Port);
    }

    [Fact]
    public async Task Peers_ExchangeMessages()
    {
        var (listener, port) = Listen();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var acceptTask = PeerFactory.Accept(listener, cts.Token, null);
        using var alt = await PeerFactory.Connect(port, TimeSpan.FromSeconds(5), cts.Token, null);
        using var mule = await acceptTask;

        alt.Send(new Message { Type = MsgType.Hello, Name = "Alt One" });
        var hello = await mule.Expect(TimeSpan.FromSeconds(5), cts.Token, MsgType.Hello);
        Assert.Equal("Alt One", hello.Name);

        mule.Send(new Message { Type = MsgType.Setup, MuleWorld = "Zodiark" });
        var setup = await alt.Expect(TimeSpan.FromSeconds(5), cts.Token, MsgType.Setup);
        Assert.Equal("Zodiark", setup.MuleWorld);
        listener.Stop();
    }

    [Fact]
    public async Task CharDonePending_IsSetOnArrivalAndClearedWhenConsumed()
    {
        var (listener, port) = Listen();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var acceptTask = PeerFactory.Accept(listener, cts.Token, null);
        using var alt = await PeerFactory.Connect(port, TimeSpan.FromSeconds(5), cts.Token, null);
        using var mule = await acceptTask;

        Assert.False(alt.CharDonePending);
        mule.Send(new Message { Type = MsgType.CharDone });
        for (var i = 0; i < 50 && !alt.CharDonePending; i++) await Task.Delay(20);
        Assert.True(alt.CharDonePending);
        await alt.Expect(TimeSpan.FromSeconds(5), cts.Token, MsgType.CharDone);
        Assert.False(alt.CharDonePending);
        listener.Stop();
    }

    [Fact]
    public async Task RoundAck_TravelsBackToTheGiver()
    {
        var (listener, port) = Listen();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var acceptTask = PeerFactory.Accept(listener, cts.Token, null);
        using var alt = await PeerFactory.Connect(port, TimeSpan.FromSeconds(5), cts.Token, null);
        using var mule = await acceptTask;

        alt.Send(new Message { Type = MsgType.RoundAck, Round = 3 });
        var ack = await mule.Expect(TimeSpan.FromSeconds(5), cts.Token, MsgType.RoundAck);
        Assert.Equal(3, ack.Round);
        listener.Stop();
    }

    [Fact]
    public async Task Expect_SkipAbortsAndTimeoutThrows()
    {
        var (listener, port) = Listen();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var acceptTask = PeerFactory.Accept(listener, cts.Token, null);
        using var alt = await PeerFactory.Connect(port, TimeSpan.FromSeconds(5), cts.Token, null);
        using var mule = await acceptTask;

        alt.Send(new Message { Type = MsgType.Skip, Text = "no trade window" });
        var ex = await Assert.ThrowsAsync<PeerAbortException>(() =>
            mule.Expect(TimeSpan.FromSeconds(5), cts.Token, MsgType.Ready));
        Assert.Contains("no trade window", ex.Message);

        await Assert.ThrowsAsync<TimeoutException>(() =>
            mule.Expect(TimeSpan.FromMilliseconds(200), cts.Token, MsgType.Ready));
        listener.Stop();
    }

    [Fact]
    public async Task Expect_ReturnsSkipWhenItIsAnAcceptedType()
    {
        var (listener, port) = Listen();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var acceptTask = PeerFactory.Accept(listener, cts.Token, null);
        using var alt = await PeerFactory.Connect(port, TimeSpan.FromSeconds(5), cts.Token, null);
        using var mule = await acceptTask;

        alt.Send(new Message { Type = MsgType.Skip, Name = "Syn", Text = "teleport failed" });
        var got = await mule.Expect(TimeSpan.FromSeconds(5), cts.Token, MsgType.Ready, MsgType.Skip);
        Assert.Equal(MsgType.Skip, got.Type);
        Assert.Equal("Syn", got.Name);
        Assert.True(mule.Connected);   // the connection stays up
        listener.Stop();
    }

    [Fact]
    public async Task Expect_DropsUnexpectedThenReturnsWanted()
    {
        var (listener, port) = Listen();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var acceptTask = PeerFactory.Accept(listener, cts.Token, null);
        using var alt = await PeerFactory.Connect(port, TimeSpan.FromSeconds(5), cts.Token, null);
        using var mule = await acceptTask;

        alt.Send(new Message { Type = MsgType.Hello });
        alt.Send(new Message { Type = MsgType.Ready, Name = "x" });
        var m = await mule.Expect(TimeSpan.FromSeconds(5), cts.Token, MsgType.Ready);
        Assert.Equal("x", m.Name);
        listener.Stop();
    }

    [Fact]
    public async Task Disconnect_IsReportedAsAbort()
    {
        var (listener, port) = Listen();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var acceptTask = PeerFactory.Accept(listener, cts.Token, null);
        var alt = await PeerFactory.Connect(port, TimeSpan.FromSeconds(5), cts.Token, null);
        using var mule = await acceptTask;
        alt.Dispose();
        await Assert.ThrowsAsync<PeerAbortException>(() =>
            mule.Expect(TimeSpan.FromSeconds(5), cts.Token, MsgType.Ready));
        listener.Stop();
    }
}
