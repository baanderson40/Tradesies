using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Tradesies.Net;

public sealed class PeerAbortException(string reason) : Exception(reason);

/// <summary>A connected TCP peer exchanging newline-delimited JSON messages.</summary>
public sealed class Peer : IDisposable
{
    private readonly TcpClient client;
    private readonly StreamWriter writer;
    private readonly Channel<Message> inbox = Channel.CreateUnbounded<Message>();
    private readonly CancellationTokenSource cts = new();
    private readonly Action<string>? log;
    private readonly string tag;
    private readonly object sendLock = new();

    public bool Connected { get; private set; } = true;

    private int charDonePending;

    /// <summary>A CharDone message has arrived that nobody has consumed yet (the partner is finished with this character).</summary>
    public bool CharDonePending => Volatile.Read(ref charDonePending) > 0;

    public Peer(TcpClient client, string tag, Action<string>? log)
    {
        this.client = client;
        this.tag = tag;
        this.log = log;
        client.NoDelay = true;
        var stream = client.GetStream();
        writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        _ = Task.Run(() => ReadLoop(stream));
    }

    private async Task ReadLoop(Stream stream)
    {
        try
        {
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (!cts.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
                if (line == null) break;
                if (line.Length == 0) continue;
                try
                {
                    var msg = Message.FromJson(line);
                    if (msg == null) continue;
                    log?.Invoke($"[{tag}] <- {msg}");
                    if (msg.Type == MsgType.CharDone) Interlocked.Increment(ref charDonePending);
                    await inbox.Writer.WriteAsync(msg).ConfigureAwait(false);
                }
                catch (Exception ex) { log?.Invoke($"[{tag}] bad message '{line}': {ex.Message}"); }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { log?.Invoke($"[{tag}] read loop ended: {ex.Message}"); }
        finally
        {
            Connected = false;
            inbox.Writer.TryComplete();
            log?.Invoke($"[{tag}] disconnected");
        }
    }

    public void Send(Message msg)
    {
        if (!Connected) throw new PeerAbortException("peer disconnected");
        lock (sendLock)
        {
            log?.Invoke($"[{tag}] -> {msg}");
            writer.WriteLine(msg.ToJson());
        }
    }

    /// <summary>
    /// Wait for a message of one of the given types. Skip/Bye from the other side abort with an exception.
    /// Other unexpected messages are logged and dropped.
    /// </summary>
    public async Task<Message> Expect(TimeSpan timeout, CancellationToken ct, params MsgType[] types)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        try
        {
            while (true)
            {
                var msg = await inbox.Reader.ReadAsync(timeoutCts.Token).ConfigureAwait(false);
                if (msg.Type == MsgType.CharDone && Volatile.Read(ref charDonePending) > 0) Interlocked.Decrement(ref charDonePending);
                if (Array.IndexOf(types, msg.Type) >= 0) return msg;
                if (msg.Type is MsgType.Skip or MsgType.Bye)
                    throw new PeerAbortException($"{msg.Type}: {msg.Text}");
                log?.Invoke($"[{tag}] dropping unexpected {msg.Type} while waiting for {string.Join('/', types)}");
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"timed out after {timeout.TotalSeconds:0}s waiting for {string.Join('/', types)}");
        }
        catch (ChannelClosedException)
        {
            throw new PeerAbortException("peer disconnected");
        }
    }

    public void Dispose()
    {
        Connected = false;
        cts.Cancel();
        try { client.Close(); } catch { /* ignore */ }
        inbox.Writer.TryComplete();
    }
}

public static class PeerFactory
{
    public static async Task<Peer> Connect(int port, TimeSpan timeout, CancellationToken ct, Action<string>? log)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var c = new TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, port, ct).ConfigureAwait(false);
                log?.Invoke($"connected to mule on port {port}");
                return new Peer(c, "alt", log);
            }
            catch (SocketException ex) when (DateTime.UtcNow < deadline)
            {
                log?.Invoke($"connect to port {port} failed ({ex.SocketErrorCode}), retrying");
                await Task.Delay(1000, ct).ConfigureAwait(false);
            }
        }
    }

    public static async Task<Peer> Accept(TcpListener listener, CancellationToken ct, Action<string>? log)
    {
        var c = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
        log?.Invoke("alt connected");
        return new Peer(c, "mule", log);
    }
}
