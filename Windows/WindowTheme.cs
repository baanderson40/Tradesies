using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace Tradesies.Windows;

/// <summary>Colour themes (shared look with Gil Banking): pushes a full ImGui style around the window.</summary>
internal sealed class WindowTheme
{
    // Palette taken from the plugin icon: gold trim and teal arrows, on deep teal-slate surfaces.
    internal static readonly WindowTheme EorzeaDark = new("eorzea-dark", "Eorzea Dark",
        background: 0x10191B, surface: 0x1A2629, hover: 0x25373B, active: 0x31494E,
        header: 0x142023, border: 0xA9801C, line: 0x2F4448,
        text: 0xE6EEEC, dim: 0x9DB1AE, accent: 0xDDA824, gold: 0xE9BE45,
        good: 0x2FC2C2, bad: 0xE57F5E, copper: 0xC9703F);

    // Light variant of the icon palette: parchment background, dark gold and teal accents, leather brown text.
    // The id stays "ishgard-frost" so saved settings keep working.
    internal static readonly WindowTheme IshgardFrost = new("ishgard-frost", "Parchment Light",
        background: 0xF6EEDD, surface: 0xE8DAC0, hover: 0xDDCBA9, active: 0xCFB88F,
        header: 0xE2D2B3, border: 0x9C7A2A, line: 0xC4AE85,
        text: 0x2E1F14, dim: 0x6B5A44, accent: 0x9A6B00, gold: 0x8A5E00,
        good: 0x0E7C7C, bad: 0xA8402A, copper: 0x9A4F26);

    internal static WindowTheme Get(string? id) => id == IshgardFrost.Id ? IshgardFrost : EorzeaDark;

    internal string Id { get; }
    internal string Label { get; }
    internal Vector4 Text { get; }
    internal Vector4 Dim { get; }
    internal Vector4 Accent { get; }
    internal Vector4 Gold { get; }
    internal Vector4 Good { get; }
    internal Vector4 Bad { get; }
    internal Vector4 Copper { get; }
    internal Vector4 Card { get; }
    internal Vector4 Grid { get; }
    private readonly (ImGuiCol Slot, Vector4 Color)[] colors;
    private const int StyleVarCount = 4;

    private WindowTheme(string id, string label, uint background, uint surface, uint hover, uint active,
        uint header, uint border, uint line, uint text, uint dim, uint accent, uint gold, uint good, uint bad, uint copper)
    {
        Id = id;
        Label = label;
        Text = Rgb(text);
        Dim = Rgb(dim);
        Accent = Rgb(accent);
        Gold = Rgb(gold);
        Good = Rgb(good);
        Bad = Rgb(bad);
        Copper = Rgb(copper);
        Card = Rgb(surface);
        Grid = Rgb(line);

        var bg = Rgb(background);
        var raised = Rgb(header);
        var edge = Rgb(border);
        var over = Rgb(hover);
        var pressed = Rgb(active);
        colors =
        [
            (ImGuiCol.Text, Text), (ImGuiCol.TextDisabled, Dim),
            (ImGuiCol.WindowBg, bg), (ImGuiCol.ChildBg, bg), (ImGuiCol.PopupBg, bg),
            (ImGuiCol.TitleBg, raised), (ImGuiCol.TitleBgActive, pressed), (ImGuiCol.TitleBgCollapsed, raised),
            (ImGuiCol.Border, edge), (ImGuiCol.BorderShadow, Vector4.Zero),
            (ImGuiCol.FrameBg, Card), (ImGuiCol.FrameBgHovered, over), (ImGuiCol.FrameBgActive, pressed),
            (ImGuiCol.Button, Card), (ImGuiCol.ButtonHovered, over), (ImGuiCol.ButtonActive, pressed),
            (ImGuiCol.Header, Card), (ImGuiCol.HeaderHovered, over), (ImGuiCol.HeaderActive, pressed),
            (ImGuiCol.Tab, Card), (ImGuiCol.TabHovered, over), (ImGuiCol.TabActive, pressed),
            (ImGuiCol.TabUnfocused, Card), (ImGuiCol.TabUnfocusedActive, raised),
            (ImGuiCol.Separator, Grid), (ImGuiCol.SeparatorHovered, edge), (ImGuiCol.SeparatorActive, Accent),
            (ImGuiCol.TableHeaderBg, raised), (ImGuiCol.TableBorderStrong, edge), (ImGuiCol.TableBorderLight, Grid),
            (ImGuiCol.TableRowBg, bg), (ImGuiCol.TableRowBgAlt, Card),
            (ImGuiCol.CheckMark, Accent), (ImGuiCol.SliderGrab, edge), (ImGuiCol.SliderGrabActive, Accent),
            (ImGuiCol.ResizeGrip, Grid), (ImGuiCol.ResizeGripHovered, edge), (ImGuiCol.ResizeGripActive, Accent),
            (ImGuiCol.ScrollbarBg, bg), (ImGuiCol.ScrollbarGrab, Grid),
            (ImGuiCol.ScrollbarGrabHovered, edge), (ImGuiCol.ScrollbarGrabActive, Accent),
            (ImGuiCol.TextSelectedBg, Accent with { W = 0.25f }),
            (ImGuiCol.NavHighlight, Accent),
        ];
    }

    internal void PushStyle()
    {
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 6 * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 4 * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4 * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.TabRounding, 4 * scale);
        foreach (var (slot, color) in colors) ImGui.PushStyleColor(slot, color);
    }

    internal void PopStyle()
    {
        ImGui.PopStyleColor(colors.Length);
        ImGui.PopStyleVar(StyleVarCount);
    }

    private static Vector4 Rgb(uint rgb) => new(
        ((rgb >> 16) & 0xff) / 255f, ((rgb >> 8) & 0xff) / 255f, (rgb & 0xff) / 255f, 1f);
}
