using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Lumina.Excel.Sheets;
using Tradesies.Logic;

namespace Tradesies.Game;

/// <summary>Game item icons for the UI (loaded lazily by Dalamud; nothing is drawn until a texture is ready).</summary>
public static class ItemIcons
{
    private static readonly Dictionary<uint, uint> IconIds = [];

    private static uint IconId(uint itemId)
    {
        if (CrystalGroups.IsGroup(itemId)) itemId = 8; // groups use a crystal's icon
        if (IconIds.TryGetValue(itemId, out var id)) return id;
        id = Plugin.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var row) ? row.Icon : 0u;
        IconIds[itemId] = id;
        return id;
    }

    private static bool TryWrap(uint itemId, bool hq, out Dalamud.Interface.Textures.TextureWraps.IDalamudTextureWrap wrap)
    {
        wrap = null!;
        var icon = IconId(itemId);
        return icon != 0 && Plugin.Textures.GetFromGameIcon(new GameIconLookup(icon, hq)).TryGetWrap(out wrap!, out _);
    }

    /// <summary>Submit an image item of the given size (an empty spacer while the texture loads, so the layout does not jump).</summary>
    public static void Draw(uint itemId, bool hq, Vector2 size)
    {
        if (TryWrap(itemId, hq, out var wrap)) ImGui.Image(wrap.Handle, size);
        else ImGui.Dummy(size);
    }

    /// <summary>Draw an icon through a draw list at a screen position (no layout item).</summary>
    public static void DrawAt(ImDrawListPtr dl, uint itemId, bool hq, Vector2 pos, Vector2 size)
    {
        if (TryWrap(itemId, hq, out var wrap)) dl.AddImage(wrap.Handle, pos, pos + size);
    }
}
