using System;
using System.Numerics;
using System.Threading.Tasks;
using Tradesies.Logic;

namespace Tradesies.Game.Mtr;

/// <summary>A route running inside MappingTheRealm. Failures are turned into <see cref="NavException"/> with the plugin's failure code.</summary>
public sealed class MtrRoute : INavRoute
{
    private readonly MtrClient client;

    public MtrRoute(MtrClient client, Task ipcTask, string what)
    {
        this.client = client;
        Completion = Watch(ipcTask, what);
        // Never leave a failure unobserved when nobody awaits the route (e.g. a nudge that was abandoned).
        _ = Completion.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
    }

    public Task Completion { get; }

    public bool IsCompleted => Completion.IsCompleted;

    public Task CancelAsync() => client.StopAsync();

    private async Task Watch(Task ipcTask, string what)
    {
        try
        {
            await ipcTask.ConfigureAwait(false);
            Log.Debug($"nav: route {what} finished");
        }
        catch (OperationCanceledException) { Log.Debug($"nav: route {what} cancelled"); throw; }
        catch (Exception ex)
        {
            var message = ex.GetBaseException().Message;
            var code = message.Contains(NavException.Busy, StringComparison.OrdinalIgnoreCase) ? NavException.Busy : "";
            string report = "";
            try
            {
                var f = await Fw.Run(client.GetLastRouteFailure).ConfigureAwait(false);
                if (code.Length == 0) code = f.Code ?? "";
                report = f.Message ?? "";
            }
            catch (Exception inner) { Log.Debug($"nav: could not read the route failure: {inner.Message}"); }

            Log.Warn($"nav: route {what} failed: [{code}] {message}{(report.Length > 0 ? $" ({report})" : "")}");
            throw new NavException(code.Length > 0 ? code : "Failed", message);
        }
    }
}

/// <summary>MappingTheRealm-backed navigator. Call on the framework thread.</summary>
public sealed class MtrNavigator(MtrClient client) : INavigator
{
    public INavRoute StartMoveNear(Vector3 target, float range)
    {
        var territory = Plugin.ClientState.TerritoryType;
        Log.Debug($"nav: PathToArea territory={territory} {target} radius={range}");
        return new MtrRoute(client, client.PathToArea(territory, target, range, false, NavOptions.Walk), $"PathToArea {target}");
    }

    public INavRoute StartMoveTo(Vector3 target)
    {
        Log.Debug($"nav: MoveToWithOptions {target}");
        return new MtrRoute(client, client.MoveTo(target, false, NavOptions.Walk), $"MoveTo {target}");
    }

    public Vector3? NearestPoint(Vector3 p, float halfExtentXZ, float halfExtentY) => client.GetNearestPointOnMesh(p, halfExtentXZ, halfExtentY);
}
