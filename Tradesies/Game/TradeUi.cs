using System;
using System.Text.RegularExpressions;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Tradesies.Logic;
using System.Linq;

namespace Tradesies.Game;

/// <summary>Low-level trade window interaction. Everything here must run on the framework thread.</summary>
public static unsafe class TradeUi
{
    private static (int slot, DateTime at) lastOffer = (-1, DateTime.MinValue);

    public static bool TradeOpen => Plugin.Condition[ConditionFlag.TradeOpen];

    public static AtkUnitBase* GetAddon(string name)
    {
        var a = (AtkUnitBase*)Plugin.GameGui.GetAddonByName(name).Address;
        return a;
    }

    public static bool AddonReady(AtkUnitBase* a) => a != null && a->IsVisible && a->UldManager.LoadedState == AtkLoadState.Loaded;

    public static IPlayerCharacter? FindPlayer(ulong cid, string name, string world) =>
        Plugin.Objects.OfType<IPlayerCharacter>().FirstOrDefault(p =>
            (cid != 0 && ContentIdOf(p) == cid) ||
            (p.Name.TextValue == name && (string.IsNullOrEmpty(world) || p.HomeWorld.Value.Name.ExtractText() == world)));

    private static ulong ContentIdOf(IPlayerCharacter p) => ((Character*)p.Address)->ContentId;

    /// <summary>Click a button by replaying its first registered event on the owning addon.</summary>
    private static void ClickButton(AtkComponentButton* button, AtkUnitBase* addon)
    {
        var res = button->AtkComponentBase.OwnerNode->AtkResNode;
        var evt = (AtkEvent*)res.AtkEventManager.Event;
        addon->ReceiveEvent(evt->State.EventType, (int)evt->Param, res.AtkEventManager.Event);
    }

    public static TradeState Local() => InventoryManager.Instance()->TradeLocalState;
    public static int LocalState() => (int)Local();
    public static TradeState Remote() => InventoryManager.Instance()->TradeRemoteState;
    public static uint PartnerEntityId() => InventoryManager.Instance()->TradePartnerEntityId;

    /// <summary>Target the player and send a trade request. Returns false if the player isn't targetable yet.</summary>
    public static bool Request(IPlayerCharacter p)
    {
        if (Plugin.Targets.Target?.Address != p.Address)
        {
            Log.Debug($"trade: targeting {p.Name}");
            Plugin.Targets.Target = p;
            return false;
        }

        Log.Info($"trade: sending request to {p.Name} (entity {p.EntityId:X})");
        InventoryManager.Instance()->SendTradeRequest(p.EntityId);
        return true;
    }

    /// <summary>Put an item stack (or part of it) into the next free trade slot. Returns true once offered.</summary>
    public static bool OfferStack(Offer o, int slotIndex)
    {
        var a = GetAddon("Trade");
        if (!AddonReady(a)) return false;
        if (Inventory.HandInFilled() > slotIndex) return true; // already placed
        if (NumericPromptOpen()) return true;                  // quantity prompt means the offer was accepted
        if (lastOffer.slot == slotIndex && DateTime.UtcNow - lastOffer.at < TimeSpan.FromSeconds(2)) return false;

        var cont = InventoryManager.Instance()->GetInventoryContainer((InventoryType)o.Container);
        var item = cont->GetInventorySlot(o.Slot);
        if (item->ItemId != o.Key.Id)
        {
            Log.Warn($"trade: slot {o.Container}:{o.Slot} no longer holds {o.Key} (now {item->ItemId})");
            throw new InvalidOperationException($"slot {o.Container}:{o.Slot} changed");
        }

        Log.Debug($"trade: offering {o.Key} x{o.Qty} from {o.Container}:{o.Slot} (stack {item->Quantity}) into slot {slotIndex}");
        lastOffer = (slotIndex, DateTime.UtcNow);
        AgentTrade.Instance()->HandleCallback((uint)o.Slot, (InventoryType)o.Container, default, 0);
        return false; // wait for the HandIn container to show it
    }

    public static bool TradeAddonReady() => AddonReady(GetAddon("Trade"));

    public static bool NumericPromptOpen() => AddonReady(GetAddon("InputNumeric"));

    public static bool SetNumeric(uint n)
    {
        var a = GetAddon("InputNumeric");
        if (!AddonReady(a)) return false;
        Log.Debug($"trade: numeric input = {n}");
        a->FireCallbackInt((int)n);
        return true;
    }

    public static bool SetGil(uint gil)
    {
        var a = GetAddon("Trade");
        if (!AddonReady(a)) return false;
        Log.Debug($"trade: set gil {gil}");
        InventoryManager.Instance()->SetTradeGilAmount(gil);
        return true;
    }

    /// <summary>Press the Trade (lock-in) button.</summary>
    public static bool LockIn()
    {
        var a = GetAddon("Trade");
        if (!AddonReady(a)) return false;
        var button = (AtkComponentButton*)a->UldManager.NodeList[3]->GetComponent();
        if (button == null || !button->IsEnabled)
        {
            Log.Debug("trade: lock-in button not enabled yet");
            return false;
        }

        Log.Info($"trade: locking in (local={Local()}, remote={Remote()})");
        ClickButton(button, a);
        return true;
    }

    public static void Cancel()
    {
        try
        {
            if (TradeOpen) { Log.Warn("trade: cancelling an open trade"); InventoryManager.Instance()->RefuseTrade(); }
            else Log.Debug("trade: cancel requested, no trade open");
        }
        catch (Exception ex) { Log.Error("trade: cancel failed", ex); }
    }

    private static Regex? tradePromptRegex;

    private static Regex TradePrompt()
    {
        if (tradePromptRegex != null) return tradePromptRegex;
        try
        {
            var text = Plugin.Data.GetExcelSheet<Addon>().GetRow(102223).Text.ExtractText();
            var pattern = Regex.Replace(Regex.Escape(text), @"<[^>]*>|\\<.*?>", ".*");
            tradePromptRegex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline);
            Log.Debug($"trade: yes/no prompt text '{text}' -> /{pattern}/");
        }
        catch (Exception ex)
        {
            Log.Warn($"trade: could not build prompt regex: {ex.Message}");
            tradePromptRegex = new Regex("$^");
        }

        return tradePromptRegex;
    }

    /// <summary>Answer Yes to the trade-related SelectYesno prompt. Returns true if one was answered.</summary>
    public static bool AnswerYesNo(string partnerName)
    {
        var a = GetAddon("SelectYesno");
        if (!AddonReady(a)) return false;
        var text = ((AddonSelectYesno*)a)->PromptText->NodeText.ToString();
        var match = TradePrompt().IsMatch(text) || (partnerName.Length > 0 && text.Contains(partnerName, StringComparison.OrdinalIgnoreCase));
        Log.Debug($"trade: SelectYesno '{text}' match={match}");
        if (!match) return false;
        a->FireCallbackInt(0);
        Log.Info("trade: answered Yes to prompt");
        return true;
    }
}
