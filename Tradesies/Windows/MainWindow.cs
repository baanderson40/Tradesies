using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Tradesies.Game;
using Tradesies.Logic;
using Tradesies.Session;

namespace Tradesies.Windows;

public sealed class MainWindow : Window
{
    private static readonly string[] TabNames = ["Overview", "Plans", "Settings", "Log"];

    private const string AltTagTip = "Set on the alt client. The mule client follows the alt's values where it uses them, so these are read-only on the mule.";
    private const string ControlNote = "Set on the alt client: the mule uses the alt's value, so this is greyed out in Mule mode.";
    private const string AltNote = "Alt only: the mule does not use this, so it is greyed out in Mule mode.";

    private readonly Configuration config;
    private readonly Characters characters;
    private readonly SessionManager session;
    private readonly Action save;

    private bool autoScroll = true;
    private int dragPlan = -1;
    private (int From, int To)? planMove;
    private bool showChars;
    private int selPlan = -1;
    private string itemQuery = "";
    private bool openConfirm;

    private readonly Dictionary<string, string> numBuf = [];
    private string? activeNum;

    private string? disabledNote;
    private bool gateOpen;

    /// <summary>Fixed width for input controls: roughly the left edge to the right end of the last tab.</summary>
    private float controlWidth = 300f;

    public MainWindow(Configuration config, Characters characters, SessionManager session, Action save) : base("Tradesies")
    {
        this.config = config;
        this.characters = characters;
        this.session = session;
        this.save = save;
        Size = new Vector2(520, 520);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(300, 250), MaximumSize = new Vector2(float.MaxValue, float.MaxValue) };
    }

    private bool IsMule => config.Role == Role.Mule;

    /// <summary>In Alt mode: what the mule sent last time (shown read-only). Null in Mule mode or before the first run.</summary>
    private ReceivedSetup? Rec => IsMule ? config.Received : null;

    /// <summary>Width of controls: fixed, never wider than the available space.</summary>
    private float CW => Math.Min(controlWidth, Math.Max(80f, ImGui.GetContentRegionAvail().X));

    // ---------------------------------------------------------------- helpers

    private void ComputeControlWidth()
    {
        var style = ImGui.GetStyle();
        var w = 0f;
        foreach (var t in TabNames) w += ImGui.CalcTextSize(t).X + style.FramePadding.X * 2f;
        w += style.ItemInnerSpacing.X * (TabNames.Length - 1);
        controlWidth = w;
    }

    /// <summary>Grey out controls that do not apply to the current role until <see cref="EndGate"/>.</summary>
    private void Gate(bool applies, string note)
    {
        if (applies) return;
        ImGui.BeginDisabled();
        disabledNote = note;
        gateOpen = true;
    }

    private void EndGate()
    {
        if (!gateOpen) return;
        ImGui.EndDisabled();
        disabledNote = null;
        gateOpen = false;
    }

    private void Tip(string text)
    {
        if (!ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) return;
        // Tooltips for greyed-out controls are submitted while ImGui's disabled state is active, which would fade them
        // too; force full opacity so they stay readable.
        ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 1f);
        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 24f);
        ImGui.PushStyleColor(ImGuiCol.Text, theme.Text);
        ImGui.TextUnformatted(text);
        ImGui.PopStyleColor();
        if (disabledNote != null)
        {
            ImGui.Spacing();
            ImGui.TextColored(theme.Gold, disabledNote);
        }

        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
        ImGui.PopStyleVar();
    }

    private static void Wrapped(string text, Vector4? color = null)
    {
        if (color is { } c) ImGui.PushStyleColor(ImGuiCol.Text, c);
        ImGui.TextWrapped(text);
        if (color != null) ImGui.PopStyleColor();
    }

    private static float CardRound => 4f * ImGuiHelpers.GlobalScale;

    private readonly HashSet<int> summaryRows = [];
    private bool queueOpen = true;
    private bool summaryOpen;
    private WindowTheme theme = WindowTheme.TealGold;
    private Vector4 Hint => theme.Accent;
    private Vector4 Warn => theme.Gold;
    private Vector4 Dim => theme.Dim;

    public override void PreDraw()
    {
        theme = WindowTheme.Get(config.Theme);
        theme.PushStyle();
    }

    public override void PostDraw() => theme.PopStyle();

    /// <summary>Rounder corners for combo boxes and their dropdown lists than the rest of the window.</summary>
    private static void PushComboRound()
    {
        var s = ImGuiHelpers.GlobalScale;
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 8f * s);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 8f * s);
    }

    private static void PopComboRound() => ImGui.PopStyleVar(2);

    /// <summary>On/off switch with a wrapping label to its right (see <see cref="Toggle"/>).</summary>
    private bool Check(string id, string label, ref bool value, string tip) => Toggle(id, label, ref value, tip);

    /// <summary>
    /// Whole-number input that shows thousands separators (1,234,567). While you type, the text is left alone;
    /// commas and other non-digits are ignored when the value is read.
    /// </summary>
    private bool NumberField(string id, ref uint value, float width, bool grouped = true)
    {
        var text = activeNum == id && numBuf.TryGetValue(id, out var typed) ? typed : value.ToString(grouped ? "N0" : "0");
        ImGui.SetNextItemWidth(width);
        var edited = ImGui.InputText($"##{id}", ref text, 16, ImGuiInputTextFlags.AutoSelectAll);
        if (ImGui.IsItemActive()) { activeNum = id; numBuf[id] = text; }
        else if (activeNum == id) { activeNum = null; numBuf.Remove(id); }

        if (!edited) return false;
        var digits = new string(text.Where(char.IsDigit).ToArray());
        value = digits.Length == 0 ? 0u : ulong.TryParse(digits, out var v) ? (uint)Math.Min(v, uint.MaxValue) : uint.MaxValue;
        return true;
    }

    /// <summary>Choice shown as joined buttons. The selected one is filled (with its own colour when given); one tooltip covers the row.</summary>
    private bool Segmented(string id, string[] labels, ref int selected, float width, string tip, Vector4[]? colors = null)
    {
        var s = ImGuiHelpers.GlobalScale;
        var height = ImGui.GetFrameHeight();
        var radius = Math.Min(8f * s, height * 0.5f);
        // equal segments, each wide enough for the longest label; the row grows past the requested width when it must (up to the window)
        var need = (labels.Max(l => ImGui.CalcTextSize(l).X) + 16f * s) * labels.Length;
        width = Math.Max(20f * s, Math.Min(Math.Max(width, need), Math.Max(width, ImGui.GetContentRegionAvail().X)));
        var each = MathF.Floor(width / labels.Length);
        var changed = false;
        var dl = ImGui.GetWindowDrawList();
        ImGui.PushID(id);
        ImGui.BeginGroup();
        for (var i = 0; i < labels.Length; i++)
        {
            if (i > 0) ImGui.SameLine(0f, 0f);
            var w = i == labels.Length - 1 ? Math.Max(20f * s, width) - each * (labels.Length - 1) : each;
            var p = ImGui.GetCursorScreenPos();
            if (ImGui.InvisibleButton($"##seg{i}", new Vector2(w, height)) && selected != i) { selected = i; changed = true; }
            var hovered = ImGui.IsItemHovered();
            if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            var on = selected == i;
            var accent = colors != null && i < colors.Length ? colors[i] : theme.Gold;
            var flags = labels.Length == 1 ? ImDrawFlags.RoundCornersAll
                : i == 0 ? ImDrawFlags.RoundCornersLeft
                : i == labels.Length - 1 ? ImDrawFlags.RoundCornersRight : ImDrawFlags.RoundCornersNone;
            var max = p + new Vector2(w, height);
            dl.AddRectFilled(p, max, U32(on ? Tint(accent, hovered ? 0.42f : 0.34f) : hovered ? theme.ControlHover : theme.Control), radius, flags);
            dl.AddRect(p, max, U32(on ? accent : theme.Grid), radius, flags);
            if (ImGui.IsItemFocused() && ImGui.GetIO().NavVisible) dl.AddRect(p - new Vector2(s), max + new Vector2(s), U32(theme.Gold), radius, flags);
            var size = ImGui.CalcTextSize(labels[i]);
            dl.PushClipRect(p, max, true);
            dl.AddText(new Vector2(p.X + Math.Max(6f * s, (w - size.X) * 0.5f), p.Y + (height - size.Y) * 0.5f), U32(on ? theme.Text : theme.Dim), labels[i]);
            dl.PopClipRect();
        }

        ImGui.EndGroup();
        ImGui.PopID();
        Tip(tip);
        return changed;
    }

    private bool SegmentField(string id, string label, ref int value, string[] labels, string tip, Vector4[]? colors = null)
    {
        ImGui.TextWrapped(label);
        return Segmented(id, labels, ref value, CW, tip, colors);
    }

    // ---- pills (small rounded read-only badges)

    private Vector2 PillSize(string text)
    {
        var s = ImGuiHelpers.GlobalScale;
        var t = ImGui.CalcTextSize(text);
        return new Vector2(t.X + 12f * s, t.Y + 2f * s);
    }

    private void DrawPill(ImDrawListPtr dl, Vector2 p, string text, Vector4 color)
    {
        var s = ImGuiHelpers.GlobalScale;
        var size = PillSize(text);
        dl.AddRectFilled(p, p + size, U32(Tint(color, 0.18f)), size.Y * 0.5f);
        dl.AddRect(p, p + size, U32(Tint(color, 0.55f)), size.Y * 0.5f);
        dl.AddText(p + new Vector2(6f * s, 1f * s), U32(color), text);
    }

    /// <summary>A pill on the current line, centred on a text line (or a frame widget's height when <paramref name="frame"/>).</summary>
    private void Pill(string text, Vector4 color, bool frame = false)
    {
        var size = PillSize(text);
        var h = frame ? ImGui.GetFrameHeight() : ImGui.GetTextLineHeight();
        var p = ImGui.GetCursorScreenPos();
        p.Y += MathF.Round(Math.Max(0f, (h - size.Y) * 0.5f));
        ImGui.Dummy(new Vector2(size.X, h));
        DrawPill(ImGui.GetWindowDrawList(), p, text, color);
    }

    /// <summary>Cut text with "..." so it fits <paramref name="maxWidth"/>.</summary>
    private static string Ellipsize(string text, float maxWidth)
    {
        if (ImGui.CalcTextSize(text).X <= maxWidth) return text;
        const string dots = "...";
        var room = maxWidth - ImGui.CalcTextSize(dots).X;
        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (ImGui.CalcTextSize(text[..mid]).X <= room) lo = mid; else hi = mid - 1;
        }

        return text[..lo].TrimEnd() + dots;
    }

    /// <summary>Gold chevron and title that opens or closes a section (replaces ImGui's full-width header bar).</summary>
    private void ChevronHeader(string id, string title, ref bool expanded, string? detail = null)
    {
        var s = ImGuiHelpers.GlobalScale;
        var lh = ImGui.GetTextLineHeight();
        var p = ImGui.GetCursorScreenPos();
        var width = Math.Max(40f * s, ImGui.GetContentRegionAvail().X);
        if (ImGui.InvisibleButton($"##{id}", new Vector2(width, lh + 2f * s))) expanded = !expanded;
        var hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        var color = hovered ? theme.Text : theme.Gold;
        var dl = ImGui.GetWindowDrawList();
        var icon = expanded ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight;
        var iconSize = IconSize(icon);
        DrawIcon(dl, icon, p + new Vector2(2f * s, (lh - iconSize.Y) * 0.5f + 1f * s), color);
        dl.AddText(p + new Vector2(18f * s, 1f * s), U32(color), title);
        if (detail != null) dl.AddText(p + new Vector2(18f * s + ImGui.CalcTextSize(title).X + 10f * s, 1f * s), U32(theme.Dim), detail);
        if (ImGui.IsItemFocused() && ImGui.GetIO().NavVisible) dl.AddRect(p - new Vector2(2f * s), p + new Vector2(width, lh + 2f * s) + new Vector2(2f * s), U32(theme.Gold), 3f * s);
    }

    /// <summary>Table header row: tinted band, muted labels and a faint gold line under it (same sorting and resizing as the default).</summary>
    private void HeadersRow()
    {
        ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
        ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, U32(theme.Band));
        var pad = ImGui.GetStyle().CellPadding;
        ImGui.PushStyleColor(ImGuiCol.Text, theme.Dim);
        for (var i = 0; i < ImGui.TableGetColumnCount(); i++)
        {
            if (!ImGui.TableSetColumnIndex(i)) continue;
            var top = ImGui.GetCursorScreenPos();
            var w = ImGui.GetContentRegionAvail().X;
            ImGui.PushID(i);
            ImGui.TableHeader(ImGui.TableGetColumnName(i));
            ImGui.PopID();
            var y = MathF.Floor(top.Y + ImGui.GetTextLineHeight() + pad.Y) - 1f;
            ImGui.GetWindowDrawList().AddLine(new Vector2(top.X - pad.X, y), new Vector2(top.X + w + pad.X, y), U32(theme.Gold with { W = 0.35f }), 1f);
        }

        ImGui.PopStyleColor();
    }

    /// <summary>Red tint for buttons that delete things. Pair with <see cref="PopDanger"/>.</summary>
    private void PushDanger()
    {
        ImGui.PushStyleColor(ImGuiCol.Button, Tint(theme.Bad, 0.30f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Tint(theme.Bad, 0.45f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, Tint(theme.Bad, 0.60f));
        ImGui.PushStyleColor(ImGuiCol.Border, Tint(theme.Bad, 0.70f));
    }

    private static void PopDanger() => ImGui.PopStyleColor(4);

    private bool ComboField(string id, string label, ref int value, string items, string tip)
    {
        ImGui.TextWrapped(label);
        ImGui.SetNextItemWidth(CW);
        PushComboRound();
        var r = ImGui.Combo($"##{id}", ref value, items);
        PopComboRound();
        Tip(tip);
        return r;
    }

    /// <summary>
    /// Write a slider's value inside its bar, at the end away from the thumb so the thumb never covers it.
    /// Call right after the slider is drawn.
    /// </summary>
    private void SliderValue(string text, float frac)
    {
        var s = ImGuiHelpers.GlobalScale;
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var size = ImGui.CalcTextSize(text);
        var x = frac < 0.5f ? max.X - size.X - 8f * s : min.X + 8f * s;
        ImGui.GetWindowDrawList().AddText(new Vector2(x, min.Y + (max.Y - min.Y - size.Y) * 0.5f), U32(theme.Text), text);
    }

    private bool SliderIntField(string id, string label, ref int value, int min, int max, string tip)
    {
        ImGui.TextWrapped(label);
        ImGui.SetNextItemWidth(CW);
        var r = ImGui.SliderInt($"##{id}", ref value, min, max, "");
        SliderValue(value.ToString(), max > min ? (value - min) / (float)(max - min) : 0f);
        Tip(tip);
        return r;
    }

    private bool SliderFloatField(string id, string label, ref float value, float min, float max, string tip)
    {
        ImGui.TextWrapped(label);
        ImGui.SetNextItemWidth(CW);
        var r = ImGui.SliderFloat($"##{id}", ref value, min, max, "");
        SliderValue(value.ToString("0.0"), max > min ? (value - min) / (max - min) : 0f);
        Tip(tip);
        return r;
    }

    // ---------------------------------------------------------------- layout

    public override void Draw()
    {
        ComputeControlWidth();
        DrawStatusLine();
        ImGui.Separator();
        // ImGui keeps a tab bar's tab order in memory (it survives plugin reloads) and only re-sorts when a tab is added.
        // Bump this suffix whenever the order of the tabs changes so the new order shows up without restarting the game.
        if (!ImGui.BeginTabBar("##tabs_v2")) return;
        if (ImGui.BeginTabItem("Overview")) { DrawOverview(); ImGui.EndTabItem(); }
        if (ImGui.BeginTabItem("Plans")) { DrawPlansTab(); ImGui.EndTabItem(); }
        if (ImGui.BeginTabItem("Settings")) { DrawSetup(); ImGui.EndTabItem(); }

        if (ImGui.BeginTabItem("Log")) { DrawLog(); ImGui.EndTabItem(); }
        ImGui.EndTabBar();
    }

    /// <summary>One line above the tabs, visible on every tab.</summary>
    private void DrawStatusLine()
    {
        var status = session.Status;
        var color = status.StartsWith("Error", StringComparison.Ordinal) ? theme.Bad : session.Running ? theme.Good : theme.Dim;
        Pill(config.Role.ToString(), color);
        ImGui.SameLine();
        ImGui.TextWrapped(Nav.WaitText is { } wait ? $"{status} - waiting for navigation: {wait}" : status);
        if (openConfirm) { ImGui.OpenPopup("Confirm start"); openConfirm = false; }
        DrawConfirm();
    }

    // ---------------------------------------------------------------- Overview

    private Vector4 Tint(Vector4 c, float t) => Vector4.Lerp(theme.Card, c, t);

    private bool ColorButton(string id, FontAwesomeIcon icon, string label, Vector4 color, float width, float strength = 0.55f)
        => ImGuiComponents.IconButtonWithText(icon, $"{label}##{id}", Tint(color, strength), Tint(color, strength + 0.3f), Tint(color, strength + 0.15f), new Vector2(width, 0));

    /// <summary>Tooltip for a queue row: the characters this plan runs with (the one being traded with right now is marked).</summary>
    private void CharactersTooltip(Plan plan, string currentName)
    {
        var known = characters.GetAll();
        ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 1f);
        ImGui.BeginTooltip();
        ImGui.TextColored(theme.Gold, $"Characters ({plan.Cids.Count})");
        if (plan.Cids.Count == 0) ImGui.TextColored(theme.Dim, "None yet. Add some on the Plans tab.");
        foreach (var cid in plan.Cids)
        {
            var info = known.FirstOrDefault(x => x.CID == cid);
            var name = info?.Name ?? $"(unknown {cid % 10000})";
            var now = currentName.Length > 0 && name == currentName;
            ImGui.TextColored(now ? theme.Accent : theme.Text, now ? $"> {name}" : $"  {name}");
            if (info != null && info.World.Length > 0) { ImGui.SameLine(); ImGui.TextColored(theme.Dim, info.World); }
        }

        ImGui.EndTooltip();
        ImGui.PopStyleVar();
    }

    /// <summary>One read-only plan row: mode tile, name, direction, and the items with their game icons and amounts.</summary>
    private void QueueRow(string title, string detail, List<ItemChip> chips, PlanMode mode, bool current, bool done, bool enabled = true, int charCount = -1, Action? hover = null)
    {
        var s = ImGuiHelpers.GlobalScale;
        var stripe = ModeColor(mode);
        var dim = done || !enabled;
        var width = Math.Max(80f * s, ImGui.GetContentRegionAvail().X);
        var tile = 28f * s;
        var textX = 10f * s + tile + 8f * s;
        var wrap = Math.Max(40f * s, width - textX - 8f * s);
        var lineH = ImGui.GetTextLineHeight();
        var detailSize = ImGui.CalcTextSize(detail, false, wrap);
        var p = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        var chipsH = FlowChips(dl, p, wrap, chips, false, theme.Text);
        var h = Math.Max(44f * s, 6f * s + lineH + detailSize.Y + (chipsH > 0 ? 3f * s + chipsH : 0f) + 6f * s);
        ImGui.Dummy(new Vector2(width, h));
        var after = ImGui.GetCursorScreenPos();
        var bg = current ? theme.ControlHover : !enabled ? Tint(theme.Dim, 0.1f) : theme.Card;
        dl.AddRectFilled(p, p + new Vector2(width, h), U32(bg), CardRound);
        dl.AddRect(p, p + new Vector2(width, h), U32(current ? theme.Accent : theme.Grid), CardRound);
        dl.AddRectFilled(p, new Vector2(p.X + 4 * s, p.Y + h), U32(dim ? Tint(stripe, 0.4f) : stripe), CardRound, ImDrawFlags.RoundCornersLeft);
        ModeTile(dl, p + new Vector2(10f * s, 8f * s), tile, mode, dim);
        var text = dim ? theme.Dim : theme.Text;
        var y = p.Y + 6f * s;
        var pillW = enabled ? 0f : PillSize("disabled").X + 8f * s;
        var shown = Ellipsize(title, Math.Max(30f * s, wrap - pillW - (charCount >= 0 ? 44f * s : 0f)));
        var shownW = ImGui.CalcTextSize(shown).X;
        dl.AddText(new Vector2(p.X + textX, y), U32(text), shown);
        if (!enabled)
        {
            dl.AddLine(new Vector2(p.X + textX, y + lineH * 0.55f), new Vector2(p.X + textX + shownW, y + lineH * 0.55f), U32(theme.Dim), 1f);
            DrawPill(dl, new Vector2(p.X + textX + shownW + 8f * s, y + (lineH - PillSize("disabled").Y) * 0.5f), "disabled", theme.Dim);
        }
        y += lineH;
        dl.AddText(ImGui.GetFont(), ImGui.GetFontSize(), new Vector2(p.X + textX, y), U32(theme.Dim), detail, wrap);
        y += detailSize.Y + 3f * s;
        FlowChips(dl, new Vector2(p.X + textX, y), wrap, chips, true, text);

        // character badge (people icon and count) at the top right: only this part opens the characters tooltip
        if (charCount >= 0 && hover != null)
        {
            var label = charCount.ToString();
            var iconSize = IconSize(FontAwesomeIcon.Users);
            var badge = new Vector2(iconSize.X + 4f * s + ImGui.CalcTextSize(label).X + 10f * s, ImGui.GetTextLineHeight() + 4f * s);
            var bp = new Vector2(p.X + width - badge.X - 6f * s, p.Y + 4f * s);
            ImGui.SetCursorScreenPos(bp);
            ImGui.InvisibleButton($"##chars{title}", badge);
            var hot = ImGui.IsItemHovered();
            dl.AddRectFilled(bp, bp + badge, U32(Tint(theme.Dim, hot ? 0.3f : 0.14f)), CardRound);
            DrawIcon(dl, FontAwesomeIcon.Users, bp + new Vector2(5f * s, (badge.Y - iconSize.Y) * 0.5f), hot ? theme.Text : theme.Dim);
            dl.AddText(bp + new Vector2(5f * s + iconSize.X + 4f * s, 2f * s), U32(hot ? theme.Text : theme.Dim), label);
            if (hot) { ImGui.SetMouseCursor(ImGuiMouseCursor.Hand); hover(); }
            ImGui.SetCursorScreenPos(after);
        }

        ImGui.Dummy(new Vector2(1, 3f * s));
    }

    private bool HasRunnablePlan() => config.Plans.Any(p => p.Enabled && p.Cids.Count > 0 && p.Entries.Any(e => e.Enabled && e.ItemId != 0));

    private void DrawOverview()
    {
        var s = ImGuiHelpers.GlobalScale;
        var pr = session.Progress;
        var running = session.Running;

        // run button
        var full = Math.Max(80f * s, ImGui.GetContentRegionAvail().X);
        var canStart = IsMule || HasRunnablePlan();
        if (running)
        {
            if (ColorButton("stop", FontAwesomeIcon.Stop, "Stop", theme.Bad, full)) session.Stop();
            Tip("Stop the run. Any open trade is cancelled and navigation stops.");
        }
        else
        {
            if (!canStart) ImGui.BeginDisabled();
            if (ColorButton("start", FontAwesomeIcon.Play, $"Start ({config.Role}{(config.DryRun ? ", dry run" : "")})", theme.Gold, full, 0.38f))
            {
                if (config.Role == Role.Alt && config.ConfirmStart) openConfirm = true;
                else session.Start();
            }

            if (!canStart) ImGui.EndDisabled();
            Tip(IsMule
                ? "Start on the mule client first: it waits for the alt client to connect and send its settings, then goes to the rendezvous."
                : canStart
                    ? "Start on the alt client after the mule is running: it logs into each plan's characters in turn and goes to the mule."
                    : "Nothing to run: add characters and items to at least one enabled plan (Plans tab).");
        }

        if (!running && !IsMule && !HasRunnablePlan()) Wrapped("No enabled plan has both characters and items.", Warn);
        if (!Nav.Available) Wrapped($"Navigation is not ready ({Nav.Status().Text}): walking will wait or fail.", Warn);

        // run progress
        if (running)
        {
            ImGui.Spacing();
            Section("Run progress");
            if (pr.PlanName.Length > 0)
                ImGui.TextWrapped(pr.PlanCount > 0 ? $"Plan {pr.PlanIndex}/{pr.PlanCount}: {pr.PlanName}" : $"Plan: {pr.PlanName}");
            if (pr.CharCount > 0)
            {
                var frac = Math.Clamp((pr.CharIndex - 1) / (float)pr.CharCount, 0f, 1f);
                RoundProgress(frac, ImGui.GetTextLineHeight() + 4f * s, $"{pr.CharIndex} / {pr.CharCount}");
                ImGui.TextWrapped($"Character {pr.CharIndex} / {pr.CharCount}: {pr.CharName} - pass {pr.Pass}");
            }
            else if (pr.CharName.Length > 0) ImGui.TextWrapped($"Serving {pr.CharName} - pass {pr.Pass}");

            if (session.Stats is { } st) ImGui.TextWrapped($"Moved so far: {st.TotalGilLong:N0} gil, {st.TotalItems().Values.Sum(v => (long)v):N0} items in {st.Moves} transfers");
        }

        // plan queue
        ChevronHeader("queuehdr", "Plan queue", ref queueOpen);
        if (queueOpen)
        {
            if (IsMule)
            {
                if (config.SeenStages.Count == 0) EmptyState(FontAwesomeIcon.Inbox, session.Running ? "Awaiting plans from the alt client..." : "No plans yet. Start the mule, then the alt client.");
                foreach (var st in config.SeenStages)
                {
                    var cur = running && st.Name == pr.PlanName;
                    QueueRow(st.Name, ModeDirection(st.Mode), EntryChips(st.Entries, st.Mode), st.Mode, cur, false);
                }
            }
            else
            {
                if (config.Plans.Count == 0) EmptyState(FontAwesomeIcon.ClipboardList, "No plans yet. Add one in the Plans tab.");
                for (var i = 0; i < config.Plans.Count; i++)
                {
                    var p = config.Plans[i];
                    var detail = $"{ModeShort(p.Mode)} - {ModeDirection(p.Mode)} - {p.Cids.Count} character{(p.Cids.Count == 1 ? "" : "s")}";
                    var isCurrent = running && p.Id == pr.PlanId;
                    QueueRow($"{i + 1}. {p.Name}", detail, EntryChips(p.Entries, p.Mode), p.Mode,
                        isCurrent, running && pr.IsDone(p.Id), p.Enabled, p.Cids.Count, () => CharactersTooltip(p, isCurrent ? pr.CharName : ""));
                }
            }
        }

        // last run summary
        if (!running && session.Summary.Length > 0)
        {
            ChevronHeader("sumhdr", "Last run summary", ref summaryOpen);
            if (summaryOpen) DrawSummary();
        }
    }

    // ---------------------------------------------------------------- last run summary

    private static List<ItemChip> SummaryChips(SummaryAmounts a)
    {
        var chips = a.Items.Select(kv => new ItemChip(kv.Key.Id, kv.Key.Hq, $"{Inventory.ItemName(kv.Key.Id)}{(kv.Key.Hq ? " HQ" : "")} x{kv.Value:N0}")).ToList();
        if (a.Gil > 0) chips.Add(new ItemChip(1, false, $"{a.Gil:N0} gil"));
        return chips;
    }

    /// <summary>A label on the left and the item chips flowing to its right.</summary>
    private void ChipsBlock(string label, Vector4 color, SummaryAmounts amounts)
    {
        var s = ImGuiHelpers.GlobalScale;
        var labelW = 74f * s;
        var width = Math.Max(60f * s, ImGui.GetContentRegionAvail().X - labelW);
        var p = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        var chips = SummaryChips(amounts);
        var h = amounts.Any ? FlowChips(dl, p + new Vector2(labelW, 0), width, chips, true, theme.Text) : ImGui.GetTextLineHeight();
        dl.AddText(p, U32(color), label);
        if (!amounts.Any) dl.AddText(p + new Vector2(labelW, 0), U32(theme.Dim), "nothing");
        ImGui.Dummy(new Vector2(1, Math.Max(h, ImGui.GetTextLineHeight()) + 2f * s));
    }

    private void SummaryBody(SummaryRow row)
    {
        if (row.Gave.Any || !row.Received.Any) ChipsBlock("Gave", theme.Give, row.Gave);
        if (row.Received.Any || !row.Gave.Any) ChipsBlock("Received", theme.Copper, row.Received);
    }

    /// <summary>The last run as a list: totals up top, one collapsed row per character (click to open), skips at the bottom.</summary>
    private void DrawSummary()
    {
        var data = session.SummaryData;
        if (data == null) { ImGui.TextWrapped(session.Summary); return; }

        var s = ImGuiHelpers.GlobalScale;
        var head = $"{data.Traded} character{(data.Traded == 1 ? "" : "s")} traded" + (data.Skipped.Count > 0 ? $", {data.Skipped.Count} skipped" : "");
        ImGui.TextUnformatted(head);
        ImGui.SameLine();
        ImGui.TextColored(theme.Dim, $"  gave {SummaryText.Brief(data.TotalGave)}  |  received {SummaryText.Brief(data.TotalReceived)}");
        ImGui.SameLine(Math.Max(0, ImGui.GetContentRegionMax().X - 24f * s));
        if (ImGuiComponents.IconButton("sumcopy", FontAwesomeIcon.Copy)) ImGui.SetClipboardText(session.Summary);
        Tip("Copy the full summary as text.");
        ImGui.Separator();

        for (var i = 0; i < data.Rows.Count; i++)
        {
            var row = data.Rows[i];
            var open = summaryRows.Contains(i);
            ChevronHeader($"sumrow{i}", row.Title, ref open, open ? null : $"gave {SummaryText.Brief(row.Gave)}  |  received {SummaryText.Brief(row.Received)}");
            if (open) summaryRows.Add(i); else summaryRows.Remove(i);
            Tip($"{row.Label}. Click to show what moved.");
            if (!open) continue;
            ImGui.Indent(14f * s);
            SummaryBody(row);
            ImGui.Unindent(14f * s);
        }

        ImGui.Separator();
        ImGui.TextColored(theme.Gold, "Total");
        ImGui.Indent(14f * s);
        SummaryBody(new SummaryRow("Total", "Total", data.TotalGave, data.TotalReceived));
        ImGui.Unindent(14f * s);

        foreach (var sk in data.Skipped) Wrapped($"Skipped {sk.Title}: {sk.Text}", Warn);
        foreach (var n in data.Notes) Wrapped($"Note {n.Title}: {n.Text}", Warn);
    }

    private void DrawConfirm()
    {
        var open = true;
        if (!ImGui.BeginPopupModal("Confirm start", ref open, ImGuiWindowFlags.AlwaysAutoResize)) return;
        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 28f);
        ImGui.TextWrapped("This run goes through these plans in order:");
        var n = 0;
        foreach (var plan in config.Plans.Where(x => x.Enabled && x.Cids.Count > 0))
        {
            ImGui.Bullet();
            ImGui.SameLine();
            ImGui.TextWrapped($"{++n}. {plan.Name} [{plan.Mode}], {plan.Cids.Count} character(s)");
        }

        if (n == 0) Wrapped("No enabled plans with characters.", Warn);
        ImGui.Spacing();
        Wrapped("Tip: enable Dry run on the mule to preview without trading.", Dim);
        ImGui.PopTextWrapPos();
        if (ImGui.Button("Start")) { ImGui.CloseCurrentPopup(); session.Start(); }
        ImGui.SameLine();
        if (ImGui.Button("Cancel")) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    // ---------------------------------------------------------------- settings cards

    private Vector2 cardStart;
    private float cardWidth;

    /// <summary>Open a settings card: rounded box with an icon, a gold title and a dim subtitle. Pair with <see cref="EndCard"/>.</summary>
    private void BeginCard(FontAwesomeIcon icon, string title, string? subtitle = null, string? tag = null, string? tagTip = null)
    {
        var s = ImGuiHelpers.GlobalScale;
        var pad = 10f * s;
        var dl = ImGui.GetWindowDrawList();
        cardStart = ImGui.GetCursorScreenPos();
        cardWidth = Math.Max(120f * s, ImGui.GetContentRegionAvail().X);
        dl.ChannelsSplit(2);
        dl.ChannelsSetCurrent(1);
        ImGui.SetCursorScreenPos(cardStart + new Vector2(pad, pad * 0.8f));
        ImGui.BeginGroup();
        ImGui.PushTextWrapPos(cardStart.X + cardWidth - pad);
        using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push()) ImGui.TextColored(theme.Gold, icon.ToIconString());
        ImGui.SameLine();
        ImGui.TextColored(theme.Gold, title);
        if (tag != null)
        {
            ImGui.SameLine();
            Pill(tag, theme.Good);
            if (tagTip != null) Tip(tagTip);
        }

        if (!string.IsNullOrEmpty(subtitle)) Wrapped(subtitle, Dim);
        ImGui.Spacing();
    }

    private void EndCard()
    {
        var s = ImGuiHelpers.GlobalScale;
        ImGui.PopTextWrapPos();
        ImGui.EndGroup();
        var bottom = ImGui.GetItemRectMax().Y + 10f * s * 0.8f;
        var dl = ImGui.GetWindowDrawList();
        dl.ChannelsSetCurrent(0);
        dl.AddRectFilled(cardStart, new Vector2(cardStart.X + cardWidth, bottom), U32(theme.Card), CardRound);
        dl.AddRect(cardStart, new Vector2(cardStart.X + cardWidth, bottom), U32(theme.Grid), CardRound);
        dl.ChannelsMerge();
        ImGui.SetCursorScreenPos(new Vector2(cardStart.X, bottom));
        ImGui.Dummy(new Vector2(1, 8f * s));
    }

    /// <summary>Just the on/off switch (no label). True when clicked; the value is flipped unless the control is gated.</summary>
    private bool Switch(string id, ref bool value, string tip)
    {
        var s = ImGuiHelpers.GlobalScale;
        var size = new Vector2(34f * s, 18f * s);
        var p = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton($"##{id}", size);
        var hovered = ImGui.IsItemHovered();
        Tip(tip);
        var dl = ImGui.GetWindowDrawList();
        var track = value ? Tint(theme.Accent, hovered ? 0.95f : 0.8f) : hovered ? theme.ControlHover : theme.Control;
        dl.AddRectFilled(p, p + size, U32(track), size.Y * 0.5f);
        if (!value) dl.AddRect(p, p + size, U32(theme.Grid), size.Y * 0.5f);
        if (ImGui.IsItemFocused() && ImGui.GetIO().NavVisible) dl.AddRect(p - new Vector2(2f * s), p + size + new Vector2(2f * s), U32(theme.Gold), size.Y * 0.5f + 2f * s);
        var knobX = value ? p.X + size.X - size.Y * 0.5f : p.X + size.Y * 0.5f;
        dl.AddCircleFilled(new Vector2(knobX, p.Y + size.Y * 0.5f), size.Y * 0.5f - 2.5f * s, U32(value ? theme.Knob : theme.Dim));
        if (clicked) value = !value;
        return clicked;
    }

    /// <summary>On/off switch with a wrapped label to its right. Clicking the label toggles it too.</summary>
    private bool Toggle(string id, string label, ref bool value, string tip)
    {
        var clicked = Switch(id, ref value, tip);
        ImGui.SameLine();
        ImGui.TextWrapped(label);
        if (ImGui.IsItemClicked() && !gateOpen) { value = !value; clicked = true; }
        Tip(tip);
        return clicked;
    }

    /// <summary>Status tag with a coloured dot, such as "MappingTheRealm - ready".</summary>
    private void StatusChip(string label, bool ok, string state)
    {
        var s = ImGuiHelpers.GlobalScale;
        var text = $"{label}: {state}";
        var color = ok ? theme.Good : theme.Bad;
        var size = new Vector2(ImGui.CalcTextSize(text).X + 26f * s, ImGui.GetTextLineHeight() + 6f * s);
        var p = ImGui.GetCursorScreenPos();
        ImGui.Dummy(size);
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(p, p + size, U32(Tint(color, 0.16f)), size.Y * 0.5f);
        dl.AddRect(p, p + size, U32(Tint(color, 0.5f)), size.Y * 0.5f);
        dl.AddCircleFilled(new Vector2(p.X + 11f * s, p.Y + size.Y * 0.5f), 4f * s, U32(color));
        dl.AddText(p + new Vector2(20f * s, 3f * s), U32(theme.Text), text);
    }

    // ---------------------------------------------------------------- Setup

    private void DrawSetup()
    {
        var changed = false;
        Wrapped(IsMule
            ? (Rec != null
                ? $"Mule: showing the settings received from the alt client ({Rec.From}, {Rec.At:g}). They are read-only here and refresh each time a run starts."
                : "Mule: this client follows the alt client's settings. They will appear here (read-only) after the first run starts.")
            : "Alt: you set where and how to meet, and the plans. The mule follows these settings and starts moving once this client connects.", Dim);
        ImGui.Spacing();

        // ---- Role
        BeginCard(FontAwesomeIcon.UserCog, "Role", "What this game client does. Run one mule client and one alt client.");
        var role = (int)config.Role;
        if (SegmentField("role", "Role", ref role, ["Mule", "Alt"],
                "What this game client does. Mule = the character that stays put and trades with everyone. Alt = the client that logs through your other characters. Run one of each."))
        {
            config.Role = (Role)role;
            changed = true;
        }

        EndCard();

        // ---- Meeting
        BeginCard(FontAwesomeIcon.MapMarkerAlt, "Meeting", "Where and how the characters meet.", "Alt", AltTagTip);
        Gate(!IsMule, ControlNote);
        var city = (int)(Rec?.City ?? config.City);
        if (SegmentField("city", "Rendezvous city", ref city, ["Limsa", "Gridania", "Ul'dah"],
                "Starter city (Limsa Lominsa, Gridania or Ul'dah) where the characters meet. Set this on the alt client; the mule client receives it automatically."))
        {
            config.City = (City)city;
            changed = true;
        }

        var mode = (int)(Rec?.Mode ?? config.Mode);
        if (SegmentField("mode", "Meeting mode", ref mode, ["Alts travel", "Mule travels"],
                "Who changes world. 'Alts travel' (alts visit the mule): each alt hops to the mule's world and returns home afterwards. 'Mule travels' (mule visits the alts): alts stay on their home worlds and the mule hops to each alt's world (alts are grouped by data center and world to minimise travel), then returns home at the end."))
        {
            config.Mode = (MeetingMode)mode;
            changed = true;
        }

        var tol = Rec?.Tolerance ?? config.ApproachTolerance;
        if (SliderFloatField("tol", "Meeting spot tolerance (yalms)", ref tol, 1f, 10f,
                "How far from the meeting point the first character to arrive may stand. Set on the alt client."))
        {
            config.ApproachTolerance = tol;
            changed = true;
        }

        var td = Rec?.TradeDistance ?? config.TradeDistance;
        if (SliderFloatField("tdist", "Trade distance (yalms)", ref td, 1f, 5f,
                "How close characters must be to each other before a trade request is sent. The game's trade range is a little under 5 yalms; the default of 3 leaves margin. Set on the alt client."))
        {
            config.TradeDistance = td;
            changed = true;
        }

        EndGate();
        EndCard();

        // ---- Run options
        BeginCard(FontAwesomeIcon.SlidersH, "Run options", "How a run behaves.", "Alt", AltTagTip);
        Gate(!IsMule, ControlNote);
        var passes = Rec?.MaxPasses ?? config.MaxPasses;
        if (SliderIntField("passes", "Max passes (revisits for PAR plans)", ref passes, 1, 6,
                "After going through a plan's characters, the mule can send the alt client back to characters that were left short once the mule has received more stock. This limits the total number of passes per plan (1 = never revisit). Only PAR plans are ever revisited. Set on the alt client."))
        {
            config.MaxPasses = passes;
            changed = true;
        }

        var reserve = Rec?.BagReserve ?? config.BagReserve;
        if (SliderIntField("reserve", "Bag slots kept free", ref reserve, 0, 20,
                "How many slots in the four main bag pages every character keeps free. A trade never fills the receiver's bags past this, so it can still pick things up afterwards. Items are only limited by bag space (crystals and gil have their own caps). Set on the alt client."))
        {
            config.BagReserve = reserve;
            changed = true;
        }

        var dry = Rec?.DryRun ?? config.DryRun;
        if (Toggle("dry", "Dry run (plan and log only, never trade)", ref dry,
                "Practice run: characters still travel and meet, and the plugin works out what would be traded and writes it to the Log, but no trade is ever opened. Set on the alt client."))
        {
            config.DryRun = dry;
            changed = true;
        }

        EndGate();

        Gate(!IsMule, AltNote);
        var confirm = config.ConfirmStart;
        if (Toggle("confirm", "Confirm plans before starting", ref confirm,
                "Alt client: show the list of plans and ask for a click before the run starts."))
        {
            config.ConfirmStart = confirm;
            changed = true;
        }

        EndGate();

        EndCard();

        // ---- This client
        BeginCard(FontAwesomeIcon.NetworkWired, "This client", "Settings for this game client only, and the link to the other one.");
        ImGui.TextWrapped("Port (localhost)");
        ImGui.SameLine();
        var link = session.Progress.Link;
        Pill(link.Length > 0 ? link : "not running", link == "connected" ? theme.Good : link.Length > 0 ? theme.Gold : theme.Dim);
        Tip("The link to the other client: not running, listening (mule waiting for the alt), connecting, or connected.");
        var port = (uint)config.Port;
        if (NumberField("port", ref port, CW, false) && port is >= 1024 and <= 65535)
        {
            config.Port = (int)port;
            changed = true;
        }

        Tip("Local network port the two game clients use to talk to each other. Must be the same on both clients (1024 to 65535). Only change it if something else already uses this port.");

        var sup = config.SuppressAutoRetainer;
        if (Toggle("sup", "Suppress AutoRetainer while running", ref sup,
                "Pauses AutoRetainer while a run is active so it does not log characters in or out on its own, and restores it afterwards."))
        {
            config.SuppressAutoRetainer = sup;
            changed = true;
        }

        EndCard();

        // ---- Appearance
        BeginCard(FontAwesomeIcon.Palette, "Appearance");
        var themeIdx = Array.IndexOf(WindowTheme.All, WindowTheme.Get(config.Theme));
        if (SegmentField("theme", "Theme", ref themeIdx, WindowTheme.All.Select(t => t.Short).ToArray(), "Colour theme of this window."))
        {
            config.Theme = WindowTheme.All[themeIdx].Id;
            changed = true;
        }

        EndCard();

        // ---- Diagnostics
        BeginCard(FontAwesomeIcon.Stethoscope, "Diagnostics");
        var dbg = config.DebugLogging;
        if (Toggle("dbg", "Debug logging", ref dbg,
                "Record detailed step-by-step messages in the Log tab. Leave this on while testing; turn it off if the log gets too noisy."))
        {
            config.DebugLogging = dbg;
            Log.DebugEnabled = dbg;
            changed = true;
        }

        characters.GetAll();
        StatusChip("MappingTheRealm", Nav.Available, Nav.Status().Ready ? "ready" : Nav.Status().Text);
        ImGui.SameLine();
        StatusChip("AutoRetainer", characters.Available, characters.Available ? "ok" : "not available");
        EndCard();

        if (changed) save();
    }

    // ---------------------------------------------------------------- Plans

    private static string ItemLabel(PlanEntry e) => e.IsGil ? "Gil" : CrystalGroups.IsGroup(e.ItemId) ? CrystalGroups.Name(e.ItemId) : $"{Inventory.ItemName(e.ItemId)}{(e.Hq ? " (HQ)" : "")}";

    /// <summary>Plan editor, drawn inside the selected plan's card: name, mode, item rows with their numbers, add-item combo.</summary>
    private bool DrawPlanBody(Plan plan, float width)
    {
        var changed = false;
        var s = ImGuiHelpers.GlobalScale;

        var en = plan.Enabled;
        if (Check("planen", "Enabled (include in the run)", ref en, "Switch off to skip this plan without deleting it.")) { plan.Enabled = en; changed = true; }

        var name = plan.Name;
        ImGui.SetNextItemWidth(Math.Max(80f * s, Math.Min(CW, width - 60f * s)));
        if (ImGui.InputText("##planname", ref name, 48)) { plan.Name = name; changed = true; }
        Tip("A label for this plan, shown on its card and in stages.");

        var mode = (int)plan.Mode;
        var modeChanged = Segmented("planmode", ["PAR", "Give", "Collect"], ref mode, Math.Max(80f * s, Math.Min(CW, width - 60f * s)),
            "How this plan moves things. PAR works both ways; Give only moves things from the character to the mule; Collect only moves things from the mule to the character. The columns below change to match.");
        if (modeChanged)
        {
            plan.Mode = (PlanMode)mode;
            changed = true;
        }

        var showKeeps = plan.Mode != PlanMode.Collect;     // character keeps
        var showMule = plan.Mode != PlanMode.Give;         // mule keeps
        var showMax = plan.Mode != PlanMode.Par;           // Give / Collect: the most to move
        var cols = 3 + (showKeeps ? 1 : 0) + (showMule ? 1 : 0) + (showMax ? 1 : 0);
        int? remove = null;
        if (plan.Entries.Count > 0 && ImGui.BeginTable("##plan", cols, ImGuiTableFlags.None))
        {
            ImGui.TableSetupColumn("On", ImGuiTableColumnFlags.WidthFixed, 44f * s);
            ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch);
            if (showKeeps) ImGui.TableSetupColumn("Keeps", ImGuiTableColumnFlags.WidthFixed, 100f * s);
            if (showMule) ImGui.TableSetupColumn("Mule keeps", ImGuiTableColumnFlags.WidthFixed, 100f * s);
            if (showMax) ImGui.TableSetupColumn(plan.Mode == PlanMode.Give ? "Give" : "Collect", ImGuiTableColumnFlags.WidthFixed, 100f * s);
            ImGui.TableSetupColumn("##del", ImGuiTableColumnFlags.WidthFixed, 36f * s);
            HeadersRow();
            for (var i = 0; i < plan.Entries.Count; i++)
            {
                var e = plan.Entries[i];
                ImGui.PushID(i);
                ImGui.TableNextRow();

                ImGui.TableNextColumn();
                var enabled = e.Enabled;
                if (Switch("en", ref enabled, "Include this line in the plan. Switch it off to ignore it without deleting it.")) { e.Enabled = enabled; changed = true; }

                ImGui.TableNextColumn();
                ItemIcons.Draw(e.ItemId, e.Hq, new Vector2(22f * s));
                ImGui.SameLine();
                ImGui.AlignTextToFramePadding();
                ImGui.TextWrapped(ItemLabel(e));
                if (CrystalGroups.IsGroup(e.ItemId)) Tip("A group row: the numbers apply to each item in the group separately. An item added on its own row overrides the group for that item.");

                if (showKeeps)
                {
                    ImGui.TableNextColumn();
                    var tgt = e.Target;
                    if (NumberField($"tgt{selPlan}_{i}", ref tgt, 92f * s)) { e.Target = tgt; changed = true; }
                    Tip(plan.Mode == PlanMode.Par
                        ? "How many each character keeps. Above it, the extra goes to the mule; below it, the mule makes up the difference (if it has it). 0 = give everything to the mule."
                        : "How many each character keeps. It gives the mule everything above this. 0 = give everything.");
                }

                if (showMule)
                {
                    ImGui.TableNextColumn();
                    var bk = e.MuleKeeps;
                    if (NumberField($"bk{selPlan}_{i}", ref bk, 92f * s)) { e.MuleKeeps = bk; changed = true; }
                    Tip(plan.Mode == PlanMode.Collect
                        ? "How many the mule keeps for itself. The mule hands the character everything above this. 0 = hand over all of it."
                        : "How many the mule never gives away. When topping up a character the mule holds this back. 0 = no reserve.");
                }

                if (showMax)
                {
                    ImGui.TableNextColumn();
                    var mx = e.MaxMove;
                    if (NumberField($"mx{selPlan}_{i}", ref mx, 92f * s)) { e.MaxMove = mx; changed = true; }
                    Tip(plan.Mode == PlanMode.Give
                        ? "The most each character gives, in total. Applied after 'Keeps'. For example gil: Keeps 0, Give 6,000,000 gives up to 6 million. 0 = no limit."
                        : "The most the mule hands each character, in total. Applied after 'Mule keeps'. 0 = no limit.");
                }

                ImGui.TableNextColumn();
                PushDanger();
                if (ImGuiComponents.IconButton(i, FontAwesomeIcon.Times)) remove = i;
                PopDanger();
                Tip("Remove this item from the plan.");
                ImGui.PopID();
            }

            ImGui.EndTable();
        }

        if (remove is { } r) { plan.Entries.RemoveAt(r); changed = true; }
        if (AddItemCombo(plan)) changed = true;
        if (DrawPlanCharacters(plan)) changed = true;
        return changed;
    }

    /// <summary>Toggle that reveals the character combo and the characters this plan applies to.</summary>
    private bool DrawPlanCharacters(Plan plan)
    {
        var changed = false;
        var s = ImGuiHelpers.GlobalScale;
        ImGui.Spacing();
        Check("showchars", $"Characters ({plan.Cids.Count})", ref showChars,
            "Show or hide the characters this plan applies to. The alt client logs into each one in turn when this plan runs.");
        if (!showChars) return false;

        ImGui.SetNextItemWidth(CW);
        PushComboRound();
        var charOpen = ImGui.BeginCombo("##addchar", "+ Add character...");
        PopComboRound();
        if (charOpen)
        {
            var list = characters.GetAll();
            if (list.Count == 0) ImGui.TextUnformatted("No characters found (AutoRetainer).");
            foreach (var c in list)
            {
                var has = plan.Cids.Contains(c.CID);
                if (has) ImGui.BeginDisabled();
                if (ImGui.Selectable($"{c.Name} @ {c.CurrentWorld}##ac{c.CID}")) { plan.Cids.Add(c.CID); changed = true; ImGui.CloseCurrentPopup(); }
                if (has) ImGui.EndDisabled();
            }

            ImGui.EndCombo();
        }

        Tip("Pick a character to add to this plan. Do not add the mule character.");

        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        var first = true;
        var known = characters.GetAll();
        foreach (var cid in plan.Cids.ToList())
        {
            var info = known.FirstOrDefault(x => x.CID == cid);
            var name = info?.Name ?? $"(unknown {cid % 10000})";
            var world = info?.World ?? "";
            var w = ImGui.CalcTextSize(name).X + ImGui.CalcTextSize(world).X + 44f * s;
            if (!first && ImGui.GetItemRectMax().X + w + ImGui.GetStyle().ItemSpacing.X < right) ImGui.SameLine();
            first = false;
            if (CharChip($"chip{cid}", name, world)) { plan.Cids.Remove(cid); changed = true; }
            Tip("Click to remove this character from the plan.");
        }

        if (plan.Cids.Count == 0) EmptyState(FontAwesomeIcon.UserPlus, "No characters yet. Use the box above to add some.");

        return changed;
    }

    /// <summary>One combo to add items: gil, crystals, what this character holds, and name search results.</summary>
    private bool AddItemCombo(Plan plan)
    {
        var added = false;
        var s = ImGuiHelpers.GlobalScale;
        ImGui.SetNextItemWidth(CW);
        PushComboRound();
        var itemOpen = ImGui.BeginCombo("##additem", "+ Add item...");
        PopComboRound();
        if (!itemOpen) { Tip("Pick gil, crystals, an item you hold, or type part of a name to search tradable items. The item is added with 0 in its number boxes; type the amounts next to it."); return false; }

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##flt", "Type to filter or search...", ref itemQuery, 64);
        var q = itemQuery.Trim().ToLowerInvariant();
        bool Has(uint id, bool hq) => plan.Entries.Any(e => e.ItemId == id && e.Hq == hq);
        bool Match(string n) => q.Length == 0 || n.ToLowerInvariant().Contains(q);

        void Pick(uint id, bool hq, string label)
        {
            var dis = Has(id, hq);
            if (dis) ImGui.BeginDisabled();
            if (ImGui.Selectable($"{label}##p{id}{(hq ? "h" : "n")}")) { plan.Entries.Add(new PlanEntry { ItemId = id, Hq = hq }); added = true; itemQuery = ""; ImGui.CloseCurrentPopup(); }
            if (dis) ImGui.EndDisabled();
        }

        if (ImGui.BeginChild("##addlist", new Vector2(0, 220f * s), false))
        {
            if (Match("gil")) { ImGui.TextColored(theme.Gold, "Gil"); Pick(PlanEntry.GilId, false, "Gil"); }

            var crystals = Enumerable.Range(2, 18).Select(i => (uint)i).Where(i => Match(Inventory.ItemName(i))).ToList();
            if (crystals.Count > 0)
            {
                ImGui.TextColored(theme.Gold, "Crystals");
                foreach (var g in CrystalGroups.Ids.Where(g => Match(CrystalGroups.Name(g)) || Match("crystal")))
                    Pick(g, false, $"{CrystalGroups.Name(g)}  (each item separately)");
                foreach (var id in crystals) Pick(id, false, Inventory.ItemName(id));
            }

            var held = Inventory.Totals().Where(kv => kv.Key.Id > 19 && Match(Inventory.ItemName(kv.Key.Id)))
                .OrderBy(kv => Inventory.ItemName(kv.Key.Id)).ThenBy(kv => kv.Key.Hq).ToList();
            if (held.Count > 0)
            {
                ImGui.TextColored(theme.Gold, "Your inventory");
                foreach (var kv in held) Pick(kv.Key.Id, kv.Key.Hq, $"{Inventory.ItemName(kv.Key.Id)}{(kv.Key.Hq ? " (HQ)" : "")}  x{kv.Value:N0}");
            }

            if (q.Length >= 2)
            {
                var found = ItemSearch.Find(q, 30).Where(f => f.Id > 19).ToList();
                if (found.Count > 0)
                {
                    ImGui.TextColored(theme.Gold, "Search results");
                    foreach (var (id, nm) in found) { Pick(id, false, nm); Pick(id, true, $"{nm} (HQ)"); }
                }
            }
            else if (q.Length == 1) ImGui.TextColored(theme.Dim, "Type 2 or more letters to search all tradable items.");

            ImGui.EndChild();
        }

        ImGui.EndCombo();
        return added;
    }

    private static string ModeShort(PlanMode m) => m switch { PlanMode.Par => "PAR", PlanMode.Give => "Give", _ => "Collect" };

    private static string ModeDirection(PlanMode m) => m switch { PlanMode.Par => "both ways", PlanMode.Give => "character to mule", _ => "mule to character" };

    private Vector4 ModeColor(PlanMode m) => m switch { PlanMode.Par => theme.Gold, PlanMode.Give => theme.Give, _ => theme.Copper };

    private string CharName(ulong cid)
    {
        var c = characters.GetAll().FirstOrDefault(x => x.CID == cid);
        return c == null ? $"(unknown {cid % 10000})" : c.Name;
    }

    // ---------------------------------------------------------------- drawing helpers

    private static FontAwesomeIcon ModeIcon(PlanMode m) => m switch
    {
        PlanMode.Par => FontAwesomeIcon.ExchangeAlt,
        PlanMode.Give => FontAwesomeIcon.Upload,
        _ => FontAwesomeIcon.Download,
    };

    private uint U32(Vector4 c) => ImGui.GetColorU32(c);

    private static Vector2 IconSize(FontAwesomeIcon icon)
    {
        using var _ = Plugin.PluginInterface.UiBuilder.IconFontHandle.Push();
        return ImGui.CalcTextSize(icon.ToIconString());
    }

    private static void DrawIconCentered(ImDrawListPtr dl, FontAwesomeIcon icon, Vector2 center, Vector4 color)
        => DrawIcon(dl, icon, center - IconSize(icon) * 0.5f, color);

    /// <summary>Rounded square in the plan's mode colour holding the mode glyph.</summary>
    private void ModeTile(ImDrawListPtr dl, Vector2 pos, float size, PlanMode mode, bool dim)
    {
        var c = ModeColor(mode);
        dl.AddRectFilled(pos, pos + new Vector2(size), U32(Tint(c, dim ? 0.12f : 0.32f)), CardRound);
        DrawIconCentered(dl, ModeIcon(mode), pos + new Vector2(size * 0.5f), dim ? Tint(c, 0.55f) : c);
    }

    /// <summary>Gold section title with a thin divider running to the right edge.</summary>
    private void Section(string title)
    {
        var avail = ImGui.GetContentRegionAvail().X;
        var p = ImGui.GetCursorScreenPos();
        ImGui.TextColored(theme.Gold, title);
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var y = (min.Y + max.Y) * 0.5f;
        ImGui.GetWindowDrawList().AddLine(new Vector2(max.X + 8f * ImGuiHelpers.GlobalScale, y), new Vector2(p.X + avail, y), U32(theme.Gold with { W = 0.35f }), 1f);
    }

    /// <summary>Rounded progress bar with a gold fill.</summary>
    private void RoundProgress(float frac, float height, string? text = null)
    {
        var width = Math.Max(40f, ImGui.GetContentRegionAvail().X);
        var p = ImGui.GetCursorScreenPos();
        ImGui.Dummy(new Vector2(width, height));
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(p, p + new Vector2(width, height), U32(theme.Grid), height * 0.5f);
        var w = width * Math.Clamp(frac, 0f, 1f);
        if (w > 1f) dl.AddRectFilled(p, p + new Vector2(Math.Max(w, height), height), U32(Tint(theme.Gold, 0.6f)), height * 0.5f);
        if (text != null)
        {
            var size = ImGui.CalcTextSize(text);
            dl.AddText(new Vector2(p.X + (width - size.X) * 0.5f, p.Y + (height - size.Y) * 0.5f), U32(theme.Text), text);
        }
    }

    /// <summary>Dim hint with an icon, for lists that have nothing in them yet.</summary>
    private void EmptyState(FontAwesomeIcon icon, string text)
    {
        using (Plugin.PluginInterface.UiBuilder.IconFontHandle.Push()) ImGui.TextColored(theme.Dim, icon.ToIconString());
        ImGui.SameLine();
        Wrapped(text, Dim);
    }

    private readonly record struct ItemChip(uint ItemId, bool Hq, string Text);

    private static List<ItemChip> EntryChips(IEnumerable<PlanEntry> entries, PlanMode mode)
        => entries.Where(e => e.Enabled && e.ItemId != 0).Select(e => new ItemChip(e.ItemId, e.Hq, mode switch
        {
            PlanMode.Collect => $"{ItemLabel(e)}{(e.MaxMove > 0 ? $" up to {e.MaxMove:N0}" : "")} (mule keeps {e.MuleKeeps:N0})",
            PlanMode.Par when e.MuleKeeps > 0 => $"{ItemLabel(e)} {e.Target:N0} (mule keeps {e.MuleKeeps:N0})",
            PlanMode.Give => $"{ItemLabel(e)}{(e.MaxMove > 0 ? $" up to {e.MaxMove:N0}" : "")} (keeps {e.Target:N0})",
            _ => $"{ItemLabel(e)} {e.Target:N0}",
        })).ToList();

    /// <summary>Lay item chips (game icon + text) out in wrapped rows; draws them when <paramref name="draw"/> is set. Returns the height used.</summary>
    private float FlowChips(ImDrawListPtr dl, Vector2 origin, float width, List<ItemChip> chips, bool draw, Vector4 textColor)
    {
        var s = ImGuiHelpers.GlobalScale;
        var icon = 16f * s;
        var line = Math.Max(icon, ImGui.GetTextLineHeight()) + 3f * s;
        float x = 0, y = 0;
        foreach (var chip in chips)
        {
            var w = icon + 4f * s + ImGui.CalcTextSize(chip.Text).X;
            if (x > 0 && x + w > width) { x = 0; y += line; }
            if (draw)
            {
                ItemIcons.DrawAt(dl, chip.ItemId, chip.Hq, origin + new Vector2(x, y), new Vector2(icon));
                dl.AddText(origin + new Vector2(x + icon + 4f * s, y + (icon - ImGui.GetTextLineHeight()) * 0.5f), U32(textColor), chip.Text);
            }

            x += w + 10f * s;
        }

        return chips.Count == 0 ? 0f : y + line;
    }

    /// <summary>Rounded tag for a character in a plan: name, home world, and an x that shows on hover. True when clicked (remove).</summary>
    private bool CharChip(string id, string name, string world)
    {
        var s = ImGuiHelpers.GlobalScale;
        var pad = 7f * s;
        var nameW = ImGui.CalcTextSize(name).X;
        var worldW = world.Length > 0 ? ImGui.CalcTextSize(world).X + 6f * s : 0f;
        var xW = 14f * s;
        var h = ImGui.GetTextLineHeight() + 6f * s;
        var size = new Vector2(pad + nameW + worldW + 6f * s + xW + pad * 0.5f, h);
        var p = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(id, size);
        var hovered = ImGui.IsItemHovered();
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(p, p + size, U32(Tint(theme.Accent, hovered ? 0.30f : 0.14f)), CardRound);
        dl.AddRect(p, p + size, U32(Tint(theme.Accent, hovered ? 0.8f : 0.35f)), CardRound);
        var ty = p.Y + 3f * s;
        dl.AddText(new Vector2(p.X + pad, ty), U32(theme.Text), name);
        if (world.Length > 0) dl.AddText(new Vector2(p.X + pad + nameW + 6f * s, ty), U32(theme.Dim), world);
        DrawIconCentered(dl, FontAwesomeIcon.Times, new Vector2(p.X + size.X - pad * 0.5f - xW * 0.5f, p.Y + h * 0.5f), hovered ? theme.Bad : theme.Dim);
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        return clicked;
    }

    // ---------------------------------------------------------------- plan cards

    /// <summary>Collapsed plan card: grip, mode tile, name and summary, a chevron, and a delete button. True when clicked (open it).</summary>
    private bool PlanCard(string id, string title, string sub, PlanMode mode, bool enabled, bool closable, out bool close, int dragIndex = -1)
    {
        var s = ImGuiHelpers.GlobalScale;
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        var size = new Vector2(Math.Max(80f * s, ImGui.GetContentRegionAvail().X), 44f * s);
        var clicked = ImGui.InvisibleButton(id, size);
        var hovered = ImGui.IsItemHovered();
        if (dragIndex >= 0)
        {
            if (ImGui.BeginDragDropSource())
            {
                dragPlan = dragIndex;
                ImGui.SetDragDropPayload("TRADESIES_PLAN", []);
                ImGui.TextUnformatted(title);
                ImGui.EndDragDropSource();
            }

            PlanDropTarget(dragIndex, p, size.X, 6f * s);
        }

        var stripe = ModeColor(mode);
        var bg = !enabled ? Tint(theme.Dim, 0.1f) : hovered ? theme.ControlHover : theme.Card;
        dl.AddRectFilled(p, p + size, U32(bg), CardRound);
        dl.AddRect(p, p + size, U32(hovered ? theme.Edge : theme.Grid), CardRound);
        dl.AddRectFilled(p, new Vector2(p.X + 4 * s, p.Y + size.Y), U32(enabled ? stripe : Tint(stripe, 0.4f)), CardRound, ImDrawFlags.RoundCornersLeft);

        var x = 12f * s;
        if (dragIndex >= 0) { DrawIcon(dl, FontAwesomeIcon.GripVertical, p + new Vector2(10 * s, 15 * s), theme.Dim); x = 28f * s; }
        ModeTile(dl, p + new Vector2(x, 10f * s), 28f * s, mode, !enabled);
        var textX = x + 28f * s + 8f * s;
        var textColor = enabled ? theme.Text : theme.Dim;
        var room = size.X - (closable ? 74f * s : 34f * s) - textX;
        var pillW = enabled ? 0f : PillSize("disabled").X + 8f * s;
        var shownTitle = Ellipsize(title, Math.Max(30f * s, room - pillW));
        var shownSub = Ellipsize(sub, Math.Max(30f * s, room));
        var titleW = ImGui.CalcTextSize(shownTitle).X;
        dl.AddText(p + new Vector2(textX, 6 * s), U32(textColor), shownTitle);
        if (!enabled)
        {
            dl.AddLine(p + new Vector2(textX, 6 * s + ImGui.GetTextLineHeight() * 0.55f), p + new Vector2(textX + titleW, 6 * s + ImGui.GetTextLineHeight() * 0.55f), U32(theme.Dim), 1f);
            DrawPill(dl, p + new Vector2(textX + titleW + 8f * s, 6 * s + (ImGui.GetTextLineHeight() - PillSize("disabled").Y) * 0.5f), "disabled", theme.Dim);
        }

        dl.AddText(p + new Vector2(textX, 26 * s), U32(theme.Dim), shownSub);
        if (hovered && (shownTitle != title || shownSub != sub)) ImGui.SetTooltip($"{title}\n{sub}");
        DrawIconCentered(dl, FontAwesomeIcon.ChevronRight, p + new Vector2(size.X - (closable ? 52f : 16f) * s, size.Y * 0.5f), theme.Dim);
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

        close = false;
        if (closable)
        {
            ImGui.SetCursorScreenPos(new Vector2(p.X + size.X - 36 * s, p.Y + (size.Y - ImGui.GetFrameHeight()) * 0.5f)); // centered with the chevron
            PushDanger();
            if (ImGuiComponents.IconButton($"del{id}", FontAwesomeIcon.Times)) close = true;
            PopDanger();
            Tip("Delete this plan.");
            ImGui.SetCursorScreenPos(new Vector2(p.X, p.Y + size.Y));
        }

        ImGui.Dummy(new Vector2(1, 4 * s));
        return clicked;
    }

    /// <summary>Draw a Font Awesome glyph with the draw list; returns its size.</summary>
    private static Vector2 DrawIcon(ImDrawListPtr dl, FontAwesomeIcon icon, Vector2 pos, Vector4 color)
    {
        using var _ = Plugin.PluginInterface.UiBuilder.IconFontHandle.Push();
        var text = icon.ToIconString();
        dl.AddText(pos, ImGui.GetColorU32(color), text);
        return ImGui.CalcTextSize(text);
    }

    /// <summary>
    /// The open card's header: a full-width row with the grip, mode tile, name, summary and a chevron.
    /// Click closes the card; drag reorders. Returns true when clicked.
    /// </summary>
    private bool DragHandleRow(string id, string title, string sub, PlanMode mode, bool enabled, float width, int dragIndex)
    {
        var s = ImGuiHelpers.GlobalScale;
        var height = 28f * s;
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.Selectable($"##{id}", false, ImGuiSelectableFlags.None, new Vector2(width, height));
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        if (ImGui.IsItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        Tip("Click to close. Drag to change the order plans run in.");
        if (ImGui.BeginDragDropSource())
        {
            dragPlan = dragIndex;
            ImGui.SetDragDropPayload("TRADESIES_PLAN", []);
            ImGui.TextUnformatted(title);
            ImGui.EndDragDropSource();
        }

        var dl = ImGui.GetWindowDrawList();
        var mid = (min.Y + max.Y) * 0.5f;
        DrawIcon(dl, FontAwesomeIcon.GripVertical, new Vector2(pos.X + 2 * s, mid - IconSize(FontAwesomeIcon.GripVertical).Y * 0.5f), theme.Dim);
        ModeTile(dl, new Vector2(pos.X + 18 * s, mid - 12 * s), 24f * s, mode, !enabled);
        var textX = pos.X + 18 * s + 24 * s + 8 * s;
        var th = ImGui.GetTextLineHeight();
        dl.PushClipRect(min, new Vector2(max.X - 24 * s, max.Y), true);
        var tcol = enabled ? ModeColor(mode) : theme.Dim;
        dl.AddText(new Vector2(textX, mid - th * 0.5f), U32(tcol), title);
        var tw = ImGui.CalcTextSize(title).X;
        if (!enabled) dl.AddLine(new Vector2(textX, mid), new Vector2(textX + tw, mid), U32(theme.Dim), 1f);
        dl.AddText(new Vector2(textX + tw + 10 * s, mid - th * 0.5f), U32(theme.Dim), sub);
        dl.PopClipRect();
        DrawIconCentered(dl, FontAwesomeIcon.ChevronDown, new Vector2(max.X - 12 * s, mid), theme.Dim);
        return clicked;
    }

    /// <summary>Drop target for the previous item: reorders plans, showing a line where the dragged plan will land.</summary>
    private void PlanDropTarget(int i, Vector2 start, float width, float pad)
    {
        if (!ImGui.BeginDragDropTarget()) return;
        var pl = ImGui.AcceptDragDropPayload("TRADESIES_PLAN", ImGuiDragDropFlags.AcceptBeforeDelivery | ImGuiDragDropFlags.AcceptNoDrawDefaultRect);
        if (!pl.IsNull && dragPlan >= 0)
        {
            var min = ImGui.GetItemRectMin();
            var max = ImGui.GetItemRectMax();
            var after = ImGui.GetMousePos().Y > (min.Y + max.Y) * 0.5f;
            var y = after ? max.Y + pad : min.Y - pad * 0.6f;
            ImGui.GetWindowDrawList().AddLine(new Vector2(start.X, y), new Vector2(start.X + width, y), ImGui.GetColorU32(theme.Accent), 3f * ImGuiHelpers.GlobalScale);
            if (pl.IsDelivery())
            {
                var to = after ? i + 1 : i;
                if (to > dragPlan) to--;
                if (to != dragPlan) planMove = (dragPlan, to);
                dragPlan = -1;
            }
        }

        ImGui.EndDragDropTarget();
    }

    private void DrawSeenStages()
    {
        Wrapped("Mule mode: plans are edited on the alt client. These are the plans the mule has received (read-only), updated each time a character arrives.", Hint);
        ImGui.Separator();
        if (config.SeenStages.Count == 0) { EmptyState(FontAwesomeIcon.Inbox, session.Running ? "Awaiting plans from the alt client..." : "No plans yet. Start the mule, then the alt client."); return; }
        foreach (var st in config.SeenStages)
            QueueRow($"{st.Name}", $"{ModeShort(st.Mode)} - {ModeDirection(st.Mode)} - received {st.At:g}", EntryChips(st.Entries, st.Mode), st.Mode, false, false);
    }

    // ---------------------------------------------------------------- Plans tab (plan cards, run in order)

    private string presetName = "";
    private string? loadedPreset;
    private string loadedPrint = "";
    private PlanPreset? pendingLoad;
    private string pendingAction = "";
    private bool openReplace;

    private bool PlansDirty => Plan.Fingerprint(config.Plans) != loadedPrint;

    private void ReplacePlans(List<Plan> plans)
    {
        config.Plans = plans.Count > 0 ? plans : [new Plan { Name = "Plan 1" }];
        selPlan = -1;
        loadedPrint = Plan.Fingerprint(config.Plans);
    }

    /// <summary>Save / Load / Clear row for plan presets. True when the plans changed.</summary>
    private bool DrawPresetBar()
    {
        var changed = false;
        var running = session.Running;
        if (loadedPrint.Length == 0) loadedPrint = Plan.Fingerprint(config.Plans);
        ImGui.BeginDisabled(running);
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Save, "Save")) { if (loadedPreset != null) presetName = loadedPreset; ImGui.OpenPopup("Save preset"); }
        Tip(running ? "Not while a run is active." : "Save the current plans as a named preset you can load again later.");
        ImGui.SameLine();
        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.FolderOpen, "Load")) ImGui.OpenPopup("Load preset");
        Tip(running ? "Not while a run is active." : "Replace the current plans with a saved preset.");
        ImGui.SameLine();
        PushDanger();
        var clearClicked = ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Trash, "Clear");
        PopDanger();
        if (clearClicked) { pendingAction = "clear"; pendingLoad = null; ImGui.OpenPopup("Confirm replace"); }
        Tip(running ? "Not while a run is active." : "Remove all plans and start with one empty plan.");
        ImGui.EndDisabled();
        if (loadedPreset != null)
        {
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(theme.Dim, loadedPreset);
            Tip("The preset these plans came from.");
            if (PlansDirty)
            {
                ImGui.SameLine();
                Pill("modified", theme.Gold, true);
                Tip("The plans have changed since this preset was saved or loaded.");
            }
        }

        // save
        if (ImGui.BeginPopup("Save preset"))
        {
            var width = 300f * ImGuiHelpers.GlobalScale;
            var picked = PresetLookup.Find(config.Presets, presetName);

            // pick an earlier preset to save over (fills the name below), or choose "New preset" to type a fresh name
            ImGui.TextUnformatted("Save over");
            ImGui.BeginDisabled(config.Presets.Count == 0);
            ImGui.SetNextItemWidth(width);
            PushComboRound();
            if (ImGui.BeginCombo("##saveover", picked != null ? $"{picked.Name}  ({picked.Plans.Count} plans)" : "New preset"))
            {
                if (ImGui.Selectable("New preset", picked == null)) presetName = "";
                foreach (var pr in PresetLookup.Sorted(config.Presets))
                    if (ImGui.Selectable($"{pr.Name}  ({pr.Plans.Count} plans, {pr.SavedAt:g})##so{pr.Name}", picked == pr)) presetName = pr.Name;
                ImGui.EndCombo();
            }

            PopComboRound();
            ImGui.EndDisabled();
            Tip(config.Presets.Count == 0
                ? "No saved presets yet. Type a name below to make the first one."
                : "Pick a saved preset to replace it with the current plans, or 'New preset' to save under a new name.");

            ImGui.TextUnformatted("Preset name");
            ImGui.SetNextItemWidth(width);
            var enter = ImGui.InputText("##presetname", ref presetName, 40, ImGuiInputTextFlags.EnterReturnsTrue);
            Tip("The name the plans are saved under. Typing the name of a saved preset replaces it.");
            var name = presetName.Trim();
            var existing = PresetLookup.Find(config.Presets, name);
            if (existing != null)
                ImGui.TextColored(Warn, $"Replaces '{existing.Name}' (saved {existing.SavedAt:g}, {existing.Plans.Count} plans) with the current {config.Plans.Count} plans.");
            ImGui.BeginDisabled(name.Length == 0);
            if (ImGui.Button("Save") || (enter && name.Length > 0))
            {
                config.Presets.RemoveAll(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                config.Presets.Add(new PlanPreset { Name = existing?.Name ?? name, Plans = config.Plans.Select(x => x.Clone()).ToList() });
                loadedPreset = existing?.Name ?? name;
                loadedPrint = Plan.Fingerprint(config.Plans);
                Log.Info($"Saved preset '{existing?.Name ?? name}' ({config.Plans.Count} plans)");
                changed = true;
                ImGui.CloseCurrentPopup();
            }

            ImGui.EndDisabled();
            ImGui.EndPopup();
        }

        // load
        PlanPreset? deletePreset = null;
        if (ImGui.BeginPopup("Load preset"))
        {
            if (config.Presets.Count == 0) ImGui.TextColored(theme.Dim, "No saved presets yet. Use Save first.");
            foreach (var pr in PresetLookup.Sorted(config.Presets))
            {
                if (ImGui.Selectable($"{pr.Name}  ({pr.Plans.Count} plans, {pr.SavedAt:g})##pre{pr.Name}", false, ImGuiSelectableFlags.DontClosePopups, new Vector2(300f * ImGuiHelpers.GlobalScale, 0)))
                {
                    pendingLoad = pr;
                    pendingAction = "load";
                    if (PlansDirty) { ImGui.CloseCurrentPopup(); openReplace = true; }
                    else { ReplacePlans(pr.Plans.Select(x => x.Clone()).ToList()); loadedPreset = pr.Name; Log.Info($"Loaded preset '{pr.Name}'"); changed = true; pendingLoad = null; ImGui.CloseCurrentPopup(); }
                }

                Tip("Load this preset.");
                ImGui.SameLine();
                if (ImGuiComponents.IconButton($"pdel{pr.Name}", FontAwesomeIcon.Times)) deletePreset = pr;
                Tip("Delete this preset (the current plans are not touched).");
            }

            ImGui.EndPopup();
        }

        if (deletePreset != null)
        {
            config.Presets.Remove(deletePreset);
            if (loadedPreset == deletePreset.Name) loadedPreset = null;
            changed = true;
        }

        // confirm replacing the current plans (opened here, outside the Load popup, so closing that popup does not close this one)
        if (openReplace) { ImGui.OpenPopup("Confirm replace"); openReplace = false; }
        if (ImGui.BeginPopup("Confirm replace"))
        {
            ImGui.TextUnformatted(pendingAction == "clear" ? "Remove all plans?" : $"Replace the current plans with '{pendingLoad?.Name}'?");
            if (PlansDirty) ImGui.TextColored(Warn, "Changes since the last save or load will be lost.");
            if (ImGui.Button("Replace"))
            {
                if (pendingAction == "clear") { ReplacePlans([]); loadedPreset = null; Log.Info("Cleared plans"); }
                else if (pendingLoad != null) { ReplacePlans(pendingLoad.Plans.Select(x => x.Clone()).ToList()); loadedPreset = pendingLoad.Name; Log.Info($"Loaded preset '{pendingLoad.Name}'"); }
                pendingLoad = null;
                changed = true;
                ImGui.CloseCurrentPopup();
            }

            ImGui.SameLine();
            if (ImGui.Button("Cancel")) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }

        return changed;
    }

    private void DrawPlansTab()
    {
        if (IsMule) { DrawSeenStages(); return; }
        characters.GetAll(); // poll so the availability note below is current
        var changed = false;
        if (config.Plans.Count == 0) { config.Plans.Add(new Plan { Name = "Plan 1" }); changed = true; }
        selPlan = Math.Clamp(selPlan, -1, config.Plans.Count - 1);
        changed |= DrawPresetBar();
        if (!characters.Available) Wrapped($"AutoRetainer IPC not available (retrying): the character list comes from AutoRetainer. {characters.LastError}", new Vector4(1f, 0.5f, 0.3f, 1f));

        planMove = null;
        int? delete = null;
        int? setSel = null;
        var s = ImGuiHelpers.GlobalScale;
        var pad = 6f * s;
        for (var i = 0; i < config.Plans.Count; i++)
        {
            var p = config.Plans[i];
            var n = p.Entries.Count(e => e.Enabled);
            var sub = $"{ModeShort(p.Mode)} - {ModeDirection(p.Mode)} - {n} entr{(n == 1 ? "y" : "ies")} - {p.Cids.Count} character{(p.Cids.Count == 1 ? "" : "s")}";
            if (i != selPlan)
            {
                if (PlanCard($"plan{i}", $"{i + 1}. {p.Name}", sub, p.Mode, p.Enabled, config.Plans.Count > 1, out var close, i)) setSel = i;
                if (close) delete = i;
                continue;
            }

            // open plan: the card expands and holds the editor
            var dl = ImGui.GetWindowDrawList();
            var start = ImGui.GetCursorScreenPos();
            var width = Math.Max(120f * s, ImGui.GetContentRegionAvail().X);
            ImGui.PushID($"planbody{i}");
            // compact spacing for the editor inside the open card only (the rest of the window keeps the default spacing)
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(6, 3) * s);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(4, 2) * s);
            ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(4, 1) * s);
            dl.ChannelsSplit(2);
            dl.ChannelsSetCurrent(1);
            ImGui.SetCursorScreenPos(start + new Vector2(pad + 4 * s, pad * 0.6f));
            ImGui.BeginGroup();
            // Header and delete button use the same offsets from the card's right edge as a closed card, so they do not move on open/close.
            var left = pad + 4 * s;
            if (DragHandleRow("hdr", $"{i + 1}. {p.Name}", sub, p.Mode, p.Enabled, Math.Max(40f * s, width - left - 40f * s), i)) setSel = -1;

            if (config.Plans.Count > 1)
            {
                var below = ImGui.GetCursorScreenPos();
                var rowMid = ImGui.GetItemRectMin().Y + ImGui.GetItemRectSize().Y * 0.5f;
                var btnH = ImGui.GetFrameHeight();
                ImGui.SetCursorScreenPos(new Vector2(start.X + width - 36 * s, rowMid - btnH * 0.5f));
                if (ImGuiComponents.IconButton("delplan", FontAwesomeIcon.Times)) delete = i;
                Tip("Delete this plan.");
                ImGui.SetCursorScreenPos(below);
            }

            changed |= DrawPlanBody(p, width - pad * 2);
            ImGui.EndGroup();
            PlanDropTarget(i, start, width, pad);
            var bottom = ImGui.GetItemRectMax().Y + pad;
            dl.ChannelsSetCurrent(0);
            var stripe = ModeColor(p.Mode);
            dl.AddRectFilled(start, new Vector2(start.X + width, bottom), U32(theme.Card), CardRound);
            dl.AddRect(start, new Vector2(start.X + width, bottom), U32(theme.Grid), CardRound);
            dl.AddRectFilled(start, new Vector2(start.X + 4 * s, bottom), U32(stripe), CardRound, ImDrawFlags.RoundCornersLeft);
            dl.ChannelsMerge();
            ImGui.SetCursorScreenPos(new Vector2(start.X, bottom));
            ImGui.Dummy(new Vector2(1, 4 * s));
            ImGui.PopStyleVar(3);
            ImGui.PopID();
        }

        if (setSel is { } ns) selPlan = ns;

        if (planMove is { } mv)
        {
            var selected = selPlan >= 0 ? config.Plans[selPlan] : null;
            var item = config.Plans[mv.From];
            config.Plans.RemoveAt(mv.From);
            config.Plans.Insert(Math.Clamp(mv.To, 0, config.Plans.Count), item);
            selPlan = selected == null ? -1 : config.Plans.IndexOf(selected);
            changed = true;
        }

        if (delete is { } d && config.Plans.Count > 1)
        {
            config.Plans.RemoveAt(d);
            selPlan = selPlan == d ? -1 : selPlan > d ? selPlan - 1 : selPlan;
            changed = true;
        }

        if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.Plus, "New plan", new Vector2(ImGui.GetContentRegionAvail().X, 0)))
        {
            config.Plans.Add(new Plan { Name = $"Plan {config.Plans.Count + 1}" });
            selPlan = config.Plans.Count - 1;
            changed = true;
        }

        Tip("Add a plan at the end of the run order and open it for editing.");
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) dragPlan = -1;
        if (changed) save();
    }

    // ---------------------------------------------------------------- Log

    private bool showInf = true, showWrn = true, showErr = true, showDbg = true, showMs;
    private string logSearch = "";
    private bool jumpLatest;

    /// <summary>Small level toggle: coloured tag with a count. Dimmed when that level is hidden.</summary>
    private bool LevelChip(string id, string label, int count, Vector4 color, ref bool on)
    {
        var s = ImGuiHelpers.GlobalScale;
        var text = $"{label} {count}";
        var size = new Vector2(ImGui.CalcTextSize(text).X + 14f * s, ImGui.GetTextLineHeight() + 6f * s);
        var p = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton($"##{id}", size);
        var hovered = ImGui.IsItemHovered();
        Tip(on ? $"Showing {label} lines. Click to hide them." : $"Hiding {label} lines. Click to show them.");
        if (clicked) on = !on;
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(p, p + size, U32(Tint(color, on ? (hovered ? 0.32f : 0.22f) : 0.06f)), size.Y * 0.5f);
        dl.AddRect(p, p + size, U32(Tint(color, on ? 0.7f : 0.25f)), size.Y * 0.5f);
        dl.AddText(p + new Vector2(7f * s, 3f * s), U32(on ? theme.Text : theme.Dim), text);
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        return clicked;
    }

    private void DrawLog()
    {
        var s = ImGuiHelpers.GlobalScale;
        var all = Log.Snapshot();

        // toolbar
        if (ImGuiComponents.IconButton("logclear", FontAwesomeIcon.Trash)) Log.Clear();
        Tip("Empty the log view.");
        ImGui.SameLine();
        var copyClicked = ImGuiComponents.IconButton("logcopy", FontAwesomeIcon.Copy);
        Tip("Copy the lines currently shown to the clipboard, e.g. to paste them when reporting a problem.");
        ImGui.SameLine();
        if (ImGuiComponents.IconButton("logjump", FontAwesomeIcon.ArrowDown)) jumpLatest = true;
        Tip("Scroll to the newest line.");
        ImGui.SameLine();
        Toggle("autoscroll", "Auto-scroll", ref autoScroll, "Keep the view at the newest message while you are at the bottom.");
        ImGui.SameLine();
        Toggle("logms", "ms", ref showMs, "Show milliseconds in the timestamps.");

        // level chips with counts
        int inf = 0, wrn = 0, err = 0, dbg = 0;
        foreach (var l in all)
        {
            if (l.Length < 17) continue;
            switch (l.Substring(13, 3)) { case "INF": inf++; break; case "WRN": wrn++; break; case "ERR": err++; break; case "DBG": dbg++; break; }
        }

        LevelChip("fInf", "INF", inf, theme.Accent, ref showInf);
        ImGui.SameLine();
        LevelChip("fWrn", "WRN", wrn, Warn, ref showWrn);
        ImGui.SameLine();
        LevelChip("fErr", "ERR", err, theme.Bad, ref showErr);
        ImGui.SameLine();
        LevelChip("fDbg", "DBG", dbg, theme.Dim, ref showDbg);

        ImGui.SetNextItemWidth(CW);
        ImGui.InputTextWithHint("##logsearch", "Search the log...", ref logSearch, 64);
        Tip("Show only lines that contain this text (not case sensitive).");

        // filtered lines
        var q = logSearch.Trim();
        var shown = new List<string>();
        foreach (var l in all)
        {
            var level = l.Length >= 16 ? l.Substring(13, 3) : "";
            var visible = level switch { "INF" => showInf, "WRN" => showWrn, "ERR" => showErr, "DBG" => showDbg, _ => true };
            if (!visible) continue;
            if (q.Length > 0 && l.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
            shown.Add(l);
        }

        if (copyClicked) ImGui.SetClipboardText(string.Join("\n", shown));
        Wrapped($"{shown.Count} of {all.Length} lines - click a line to copy it", Dim);

        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, CardRound);
        ImGui.BeginChild("##log", Vector2.Zero, true);
        if (shown.Count == 0) EmptyState(FontAwesomeIcon.Filter, "No lines match the filters.");
        foreach (var line in shown)
        {
            // "HH:mm:ss.fff LVL message"
            if (line.Length < 17 || line[12] != ' ' || line[16] != ' ') { Wrapped(line, theme.Text); continue; }
            var time = showMs ? line[..12] : line[..8];
            var level = line.Substring(13, 3);
            var msg = line[17..];
            var color = level switch { "ERR" => theme.Bad, "WRN" => Warn, "DBG" => Dim, _ => theme.Accent };
            var rowMin = ImGui.GetCursorScreenPos();
            ImGui.TextColored(theme.Dim, time);
            ImGui.SameLine();
            var p = ImGui.GetCursorScreenPos();
            var tw = ImGui.CalcTextSize(level).X;
            var dl = ImGui.GetWindowDrawList();
            dl.AddRectFilled(new Vector2(p.X - 3 * s, p.Y), new Vector2(p.X + tw + 3 * s, p.Y + ImGui.GetTextLineHeight()), U32(Tint(color, 0.28f)), CardRound);
            ImGui.TextColored(color, level);
            ImGui.SameLine();
            ImGui.PushStyleColor(ImGuiCol.Text, level == "DBG" ? theme.Dim : theme.Text);
            ImGui.TextWrapped(msg);
            ImGui.PopStyleColor();

            // row highlight: tinted background for warnings and errors, light highlight under the mouse, click copies
            var rowMax = new Vector2(rowMin.X + ImGui.GetContentRegionAvail().X, ImGui.GetItemRectMax().Y);
            if (level is "ERR" or "WRN") dl.AddRectFilled(rowMin, rowMax, U32(color with { W = 0.10f }), CardRound);
            if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(rowMin, rowMax))
            {
                dl.AddRectFilled(rowMin, rowMax, U32(theme.Text with { W = 0.06f }), CardRound);
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) ImGui.SetClipboardText(line);
            }
        }

        if (jumpLatest) { ImGui.SetScrollHereY(1f); jumpLatest = false; }
        else if (autoScroll && ImGui.GetScrollY() >= ImGui.GetScrollMaxY() - 5) ImGui.SetScrollHereY(1f);
        ImGui.EndChild();
        ImGui.PopStyleVar();
    }
}
