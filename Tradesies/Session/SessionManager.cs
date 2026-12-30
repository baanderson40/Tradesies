using System;
using System.Threading;
using System.Threading.Tasks;
using Tradesies.Game;
using Tradesies.Logic;

namespace Tradesies.Session;

/// <summary>Owns the running mule/alt session task.</summary>
public sealed class SessionManager(Configuration cfg, Characters characters, Action save) : IDisposable
{
    private CancellationTokenSource? cts;
    private Task? task;

    public string Status { get; private set; } = "Idle";
    public string Summary { get; private set; } = "";

    /// <summary>The same summary as data, for drawing it as a list.</summary>
    public SummaryData? SummaryData { get; private set; }
    public RunProgress Progress { get; } = new();

    /// <summary>Tallies of the current (or last) run, for live totals.</summary>
    public SessionStats? Stats { get; private set; }
    public bool Running => task is { IsCompleted: false };

    public void Start()
    {
        if (Running) { Log.Warn("session: already running"); return; }
        Log.DebugEnabled = cfg.DebugLogging;
        cts = new CancellationTokenSource();
        var ct = cts.Token;
        Log.Info($"session: START role={cfg.Role}");
        var nav = Nav.Status();
        Log.Info($"session: navigation {nav.State}: {nav.Text}");
        if (!nav.Installed) Log.Warn("session: MappingTheRealm is not available; walking will wait for it and then fail");
        var stats = new SessionStats();
        Stats = stats;
        Progress.Reset();
        Summary = "";
        SummaryData = null;
        task = Task.Run(async () =>
        {
            bool? previousSuppressed = null;
            try
            {
                if (cfg.SuppressAutoRetainer)
                {
                    previousSuppressed = characters.GetSuppressed();
                    Log.Info($"session: AutoRetainer suppressed was {previousSuppressed?.ToString() ?? "unknown"}; suppressing");
                    characters.SetSuppressed(true);
                }

                if (cfg.Role == Role.Mule) await new MuleSession(cfg, stats, s => Status = s, save, Progress).Run(ct);
                else await new AltSession(cfg, characters, stats, s => Status = s, Progress).Run(ct);
                Status = "Finished";
            }
            catch (OperationCanceledException) { Status = "Stopped"; Log.Info("session: cancelled"); }
            catch (Exception ex) { Status = $"Error: {ex.Message}"; Log.Error("session: failed", ex); }
            finally
            {
                await Fw.Run(() => { Nav.Stop(); TradeUi.Cancel(); }).ConfigureAwait(false);
                if (cfg.SuppressAutoRetainer && previousSuppressed != null)
                {
                    Log.Info($"session: restoring AutoRetainer suppressed = {previousSuppressed}");
                    characters.SetSuppressed(previousSuppressed.Value);
                }

                Summary = stats.Summarize(Inventory.ItemName);
                SummaryData = stats.Snapshot();
                foreach (var line in Summary.Split('\n')) Log.Info($"summary: {line.TrimEnd()}");
            }
        });
    }

    public void Stop()
    {
        if (!Running) return;
        Log.Info("session: STOP requested");
        cts?.Cancel();
    }

    public void Dispose()
    {
        cts?.Cancel();
        try { task?.Wait(2000); } catch { /* ignore */ }
        cts?.Dispose();
    }
}
