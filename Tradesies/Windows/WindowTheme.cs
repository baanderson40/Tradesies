using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility;

namespace Tradesies.Windows;

/// <summary>
/// Colour themes. The two Tradesies palettes replace Dalamud's colours; the Dalamud theme leaves them alone.
/// Same structure as Retainer Repricer's themes: controls are a step lighter than the cards and outlined, gold marks the
/// selected tab and focus, ivory text sits on teal panels. Push in <c>PreDraw</c>, pop in <c>PostDraw</c>.
/// </summary>
internal sealed class WindowTheme
{
    // Icon palette: deep teal #005B70, bright turquoise #109BAE, antique gold #C68A28, golden yellow #F6CB69,
    // cognac #94502D, espresso #3D2119, copper #BD7951. Ids stay "eorzea-dark" / "ishgard-frost" so saved settings keep working.
    internal static readonly WindowTheme TealGold = new("eorzea-dark", "Teal & Gold", new Palette(
        Background: 0x0E1B1F, Surface: 0x162A30, Hover: 0x213E46, Active: 0x2A4F59,
        Header: 0x122328, Border: 0x36575F, Line: 0x2A4249,
        Text: 0xF2E8D1, Dim: 0xAEB9B6, Accent: 0x1AA5B8, Gold: 0xDDB05A,
        Good: 0x4FC3CF, Give: 0xA98BE0, Bad: 0xE57F5E, Copper: 0xBD7951, TabSelected: 0x5C4A22,
        Control: 0x1E3840, ControlHover: 0x27474F, ControlActive: 0x30565F,
        TableHeader: 0x22383F, TitleBg: 0x122328, TitleActive: 0x2A4F59, ScrollGrab: 0x2A4249));

    // Light variant: ivory surfaces, dark teal text and accents, dark gold. Large surfaces stay pale because ImGui draws
    // title text in the shared text colour.
    internal static readonly WindowTheme IvoryTeal = new("ishgard-frost", "Ivory & Teal", new Palette(
        Background: 0xF4EEE1, Surface: 0xFFFBF2, Hover: 0xE8DFCB, Active: 0xDED2B7,
        Header: 0xFBF6EA, Border: 0xC7B993, Line: 0xE3D9C3,
        Text: 0x16303A, Dim: 0x5E7378, Accent: 0x005B70, Gold: 0xA2761C,
        Good: 0x007C8C, Give: 0x6B4FA8, Bad: 0xA8402A, Copper: 0x94502D, TabSelected: 0xE9D6A3,
        Control: 0xF1EBDD, ControlHover: 0xE8DFCB, ControlActive: 0xDED2B7,
        TableHeader: 0xECE3CD, TitleBg: 0xE6DCC4, TitleActive: 0xDCCBA0, ScrollGrab: 0xC7B993));

    internal static readonly WindowTheme Dalamud = new("dalamud", "Dalamud", null);

    internal static readonly WindowTheme[] All = [TealGold, IvoryTeal, Dalamud];

    internal static WindowTheme Get(string? id) => All.FirstOrDefault(t => t.Id == id) ?? TealGold;

    internal string Id { get; }
    internal string Label { get; }

    /// <summary>One word for the theme selector.</summary>
    internal string Short => Label.Split(' ')[0];
    private readonly Palette? palette;
    private readonly (ImGuiCol Slot, Vector4 Color)[] colors;
    private int pushedVars;

    private WindowTheme(string id, string label, Palette? palette)
    {
        Id = id;
        Label = label;
        this.palette = palette;
        colors = palette is { } p ? BuildColors(p) : [];
    }

    // The Dalamud theme reads its colours from the live ImGui style.
    internal Vector4 Text => palette is { } p ? Rgb(p.Text) : ImGui.GetStyle().Colors[(int)ImGuiCol.Text];
    internal Vector4 Dim => palette is { } p ? Rgb(p.Dim) : ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled];
    internal Vector4 Accent => palette is { } p ? Rgb(p.Accent) : ImGuiColors.TankBlue;
    internal Vector4 Gold => palette is { } p ? Rgb(p.Gold) : ImGuiColors.DalamudYellow;
    internal Vector4 Good => palette is { } p ? Rgb(p.Good) : ImGuiColors.HealerGreen;
    internal Vector4 Give => palette is { } p ? Rgb(p.Give) : ImGuiColors.ParsedPurple;
    internal Vector4 Bad => palette is { } p ? Rgb(p.Bad) : ImGuiColors.DalamudRed;
    internal Vector4 Copper => palette is { } p ? Rgb(p.Copper) : ImGuiColors.DalamudOrange;
    internal Vector4 Card => palette is { } p
        ? Rgb(p.Surface)
        : Vector4.Lerp(ImGui.GetStyle().Colors[(int)ImGuiCol.WindowBg], Vector4.One, 0.05f) with { W = 1f };
    // Resting and hover fills for controls, the table header band, and the knob that sits on an "on" switch track.
    internal Vector4 Control => palette is { } p ? Rgb(p.Control) : ImGui.GetStyle().Colors[(int)ImGuiCol.Button];
    internal Vector4 ControlHover => palette is { } p ? Rgb(p.ControlHover) : ImGui.GetStyle().Colors[(int)ImGuiCol.ButtonHovered];
    internal Vector4 Edge => palette is { } p ? Rgb(p.Border) : ImGui.GetStyle().Colors[(int)ImGuiCol.Border];
    internal Vector4 Band => palette is { } p ? Rgb(p.TableHeader) : ImGui.GetStyle().Colors[(int)ImGuiCol.TableHeaderBg];
    internal Vector4 Knob => palette is { } p && Rgb(p.Background).X > 0.5f ? Vector4.One : Text;
    internal Vector4 Grid => palette is { } p ? Rgb(p.Line) : ImGui.GetStyle().Colors[(int)ImGuiCol.Border];

    internal void PushStyle()
    {
        var s = ImGuiHelpers.GlobalScale;
        pushedVars = 0;
        Var(ImGuiStyleVar.WindowRounding, 6 * s);
        Var(ImGuiStyleVar.ChildRounding, 5 * s);
        Var(ImGuiStyleVar.PopupRounding, 4 * s);
        Var(ImGuiStyleVar.FrameRounding, 4 * s);
        Var(ImGuiStyleVar.GrabRounding, 4 * s);
        Var(ImGuiStyleVar.TabRounding, 4 * s);
        Var(ImGuiStyleVar.ScrollbarRounding, 6 * s);
        // Tradesies palettes outline every frame so fields and buttons stand off the cards; Dalamud is unchanged.
        if (palette != null) Var(ImGuiStyleVar.FrameBorderSize, Math.Max(1f, MathF.Round(s)));
        foreach (var (slot, color) in colors) ImGui.PushStyleColor(slot, color);
    }

    internal void PopStyle()
    {
        if (colors.Length > 0) ImGui.PopStyleColor(colors.Length);
        if (pushedVars > 0) ImGui.PopStyleVar(pushedVars);
        pushedVars = 0;
    }

    private void Var(ImGuiStyleVar slot, float value)
    {
        ImGui.PushStyleVar(slot, value);
        pushedVars++;
    }

    private static (ImGuiCol Slot, Vector4 Color)[] BuildColors(Palette p)
    {
        var bg = Rgb(p.Background);
        var surface = Rgb(p.Surface);
        var header = Rgb(p.Header);
        var border = Rgb(p.Border);
        var line = Rgb(p.Line);
        var gold = Rgb(p.Gold);
        var accent = Rgb(p.Accent);
        var good = Rgb(p.Good);
        var tabSelected = Rgb(p.TabSelected);
        var control = Rgb(p.Control);
        var controlHover = Rgb(p.ControlHover);
        var controlActive = Rgb(p.ControlActive);
        return
        [
            (ImGuiCol.Text, Rgb(p.Text)), (ImGuiCol.TextDisabled, Rgb(p.Dim)),
            (ImGuiCol.WindowBg, bg), (ImGuiCol.ChildBg, Vector4.Zero), (ImGuiCol.PopupBg, header),
            (ImGuiCol.TitleBg, Rgb(p.TitleBg)), (ImGuiCol.TitleBgActive, Rgb(p.TitleActive)), (ImGuiCol.TitleBgCollapsed, Rgb(p.TitleBg)),
            (ImGuiCol.MenuBarBg, header),
            (ImGuiCol.Border, border), (ImGuiCol.BorderShadow, Vector4.Zero),
            (ImGuiCol.FrameBg, control), (ImGuiCol.FrameBgHovered, controlHover), (ImGuiCol.FrameBgActive, controlActive),
            (ImGuiCol.Button, control), (ImGuiCol.ButtonHovered, controlHover), (ImGuiCol.ButtonActive, controlActive),
            (ImGuiCol.Header, control), (ImGuiCol.HeaderHovered, controlHover), (ImGuiCol.HeaderActive, controlActive),
            (ImGuiCol.Tab, control), (ImGuiCol.TabHovered, controlHover), (ImGuiCol.TabActive, tabSelected),
            (ImGuiCol.TabUnfocused, control), (ImGuiCol.TabUnfocusedActive, tabSelected),
            (ImGuiCol.Separator, line), (ImGuiCol.SeparatorHovered, border), (ImGuiCol.SeparatorActive, gold),
            (ImGuiCol.TableHeaderBg, Rgb(p.TableHeader)), (ImGuiCol.TableBorderStrong, line), (ImGuiCol.TableBorderLight, line),
            (ImGuiCol.TableRowBg, Vector4.Zero), (ImGuiCol.TableRowBgAlt, surface with { W = 0.55f }),
            (ImGuiCol.CheckMark, good), (ImGuiCol.SliderGrab, gold with { W = 0.75f }), (ImGuiCol.SliderGrabActive, gold),
            (ImGuiCol.ResizeGrip, line), (ImGuiCol.ResizeGripHovered, border), (ImGuiCol.ResizeGripActive, gold),
            (ImGuiCol.ScrollbarBg, bg), (ImGuiCol.ScrollbarGrab, Rgb(p.ScrollGrab)),
            (ImGuiCol.ScrollbarGrabHovered, border), (ImGuiCol.ScrollbarGrabActive, gold),
            (ImGuiCol.TextSelectedBg, gold with { W = 0.28f }),
            (ImGuiCol.DragDropTarget, gold),
            (ImGuiCol.NavHighlight, accent),
            (ImGuiCol.ModalWindowDimBg, new Vector4(0.02f, 0.05f, 0.06f, 0.55f)),
        ];
    }

    private static Vector4 Rgb(uint rgb) => new(
        ((rgb >> 16) & 0xff) / 255f, ((rgb >> 8) & 0xff) / 255f, (rgb & 0xff) / 255f, 1f);

    private readonly record struct Palette(
        uint Background, uint Surface, uint Hover, uint Active, uint Header, uint Border, uint Line,
        uint Text, uint Dim, uint Accent, uint Gold, uint Good, uint Give, uint Bad, uint Copper, uint TabSelected,
        uint Control, uint ControlHover, uint ControlActive, uint TableHeader,
        uint TitleBg, uint TitleActive, uint ScrollGrab);
}
