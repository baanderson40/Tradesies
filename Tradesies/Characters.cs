using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin;

namespace Tradesies;

/// <summary>Character discovery through AutoRetainer IPC.</summary>
public sealed class Characters
{
    private readonly IDalamudPluginInterface pi;
    private DateTime lastRefresh = DateTime.MinValue;
    private List<CharacterInfo> cache = [];

    private bool? lastLogged;

    public bool Available { get; private set; }

    /// <summary>Why the last poll failed (empty when it worked).</summary>
    public string LastError { get; private set; } = "";

    public Characters(IDalamudPluginInterface pi) => this.pi = pi;

    public IReadOnlyList<CharacterInfo> GetAll()
    {
        // Poll: retry every second while unavailable (AutoRetainer may load after us), every 5 seconds once it works.
        if (DateTime.UtcNow - lastRefresh < TimeSpan.FromSeconds(Available ? 5 : 1))
            return cache;
        lastRefresh = DateTime.UtcNow;

        try
        {
            var cids = pi.GetIpcSubscriber<List<ulong>>("AutoRetainer.GetRegisteredCIDs").InvokeFunc();
            var getData = pi.GetIpcSubscriber<ulong, CharacterInfo>("AutoRetainer.GetOfflineCharacterData");
            cache = cids.Select(cid => getData.InvokeFunc(cid))
                        .Where(c => c != null)
                        .OrderBy(c => c.Name)
                        .ToList();
            Available = true;
            LastError = "";
            if (lastLogged != true) { lastLogged = true; Log.Info($"characters: AutoRetainer IPC available, {cache.Count} characters"); }
        }
        catch (Exception ex)
        {
            Available = false;
            LastError = ex.Message;
            if (lastLogged != false) { lastLogged = false; Log.Warn($"characters: AutoRetainer IPC unavailable ({ex.GetType().Name}: {ex.Message}); will keep retrying"); }
        }

        return cache;
    }

    /// <summary>Read AutoRetainer's suppressed flag, or null if unavailable.</summary>
    public bool? GetSuppressed()
    {
        try { return pi.GetIpcSubscriber<bool>("AutoRetainer.GetSuppressed").InvokeFunc(); }
        catch (Exception ex) { Plugin.Log.Debug("AutoRetainer.GetSuppressed failed: {Msg}", ex.Message); return null; }
    }

    public bool SetSuppressed(bool value)
    {
        try { pi.GetIpcSubscriber<bool, object>("AutoRetainer.SetSuppressed").InvokeAction(value); return true; }
        catch (Exception ex) { Plugin.Log.Debug("AutoRetainer.SetSuppressed failed: {Msg}", ex.Message); return false; }
    }
}
