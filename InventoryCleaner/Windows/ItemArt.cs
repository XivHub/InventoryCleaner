using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text;
using Dalamud.Interface.Textures;
using InventoryCleaner.Game;
using InventoryCleaner.Models;

namespace InventoryCleaner.Windows;

/// <summary>
/// What the windows draw that is the game's or the plugin's own rather than the XivHub theme's: item icons,
/// item names in their rarity colour, and the two markers the discard grid puts on an item. Everything else
/// comes from the <c>Hub</c> library (XivHubPluginKit UI/STYLE-GUIDE.md, "Domain colour is not theme colour").
/// </summary>
internal static class ItemArt
{
    /// <summary>Value recoverable somewhere other than the bin: Grand Company seals.</summary>
    internal static readonly Vector4 Seals = new(0.310f, 0.765f, 0.780f, 1f);

    /// <summary>Materia waiting to be extracted.</summary>
    internal static readonly Vector4 Materia = new(0.722f, 0.537f, 0.910f, 1f);

    /// <summary>The item's name with the HQ glyph when it is high quality.</summary>
    internal static string Label(InventoryItem item)
        => item.IsHq ? string.Concat(item.Name, " ", SeIconChar.HighQuality.ToIconString()) : item.Name;

    /// <summary>
    /// The item's name in its rarity colour, the way the game draws it. Drawn on the draw list: the colour is
    /// the game's, not one the theme should hand out.
    /// </summary>
    internal static void RarityName(InventoryItem item)
    {
        var text = Label(item);
        var pos = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().AddText(pos, Sheets.RarityColorU32(item.ItemId), text);
        ImGui.Dummy(ImGui.CalcTextSize(text));
    }

    /// <summary>
    /// The item's game icon at <paramref name="size"/> pixels square, HQ variant where applicable. Reserves the
    /// space either way so rows stay aligned while textures are still loading.
    /// </summary>
    internal static void ItemIcon(uint itemId, bool hq, float size)
    {
        var iconId = Sheets.IconId(itemId);
        if (iconId != 0)
        {
            var wrap = Plugin.Texture.GetFromGameIcon(new GameIconLookup(iconId, itemHq: hq)).GetWrapOrEmpty();
            if (!wrap.Handle.IsNull)
            {
                ImGui.Image(wrap.Handle, new Vector2(size, size));
                return;
            }
        }

        ImGui.Dummy(new Vector2(size, size));
    }
}
