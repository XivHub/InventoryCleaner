using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility.Raii;
using FFXIVClientStructs.FFXIV.Client.Game;
using InventoryCleaner.Game;
using InventoryCleaner.Models;
using XivHubPluginKit.UI;
using InventoryItem = InventoryCleaner.Models.InventoryItem;

namespace InventoryCleaner.Windows;

/// <summary>
/// The discard picker's item grid: one square cell per candidate, painted with the item's game icon
/// over a frame tinted in its rarity color (white common, green uncommon, blue rare, purple relic,
/// pink aetherial), so rarity is readable at a glance without hovering. Left-click toggles a cell
/// into the caller's selection set, which is keyed by (container, slot) — the same identity the
/// discard executor re-verifies against live game state.
/// </summary>
internal static class DiscardGrid
{
    private const float SlotRounding = 3f;
    private const float Gap = 4f;

    /// <summary>
    /// Draws the grid of <paramref name="items"/> into the available content region, toggling
    /// membership in <paramref name="selection"/> on click. <paramref name="cellScale"/> is in text
    /// line heights (clamped 2-8), so cells track the user's font size. <paramref name="height"/> is the
    /// scrolling region's height; negative leaves that much room under it.
    /// </summary>
    internal static void Draw(
        IReadOnlyList<InventoryItem> items,
        HashSet<(InventoryType Container, int Slot)> selection,
        float cellScale,
        float height)
    {
        using var scroll = Hub.Scroll("discardgrid", height);
        if (items.Count == 0)
        {
            Hub.Text("Nothing discardable: every gear item in your bags is equipped, in a gearset, or allowlisted.", Hub.Tone.Muted);
            return;
        }

        var cell = ImGui.GetTextLineHeight() * Math.Clamp(cellScale, 2f, 8f);
        var gap = Hub.Px(Gap);
        var perRow = Math.Max(1, (int)((ImGui.GetContentRegionAvail().X + gap) / (cell + gap)));
        var origin = ImGui.GetCursorScreenPos();

        for (var i = 0; i < items.Count; i++)
        {
            ImGui.SetCursorScreenPos(origin + new Vector2(i % perRow, i / perRow) * (cell + gap));
            DrawCell(items[i], selection, cell);
        }

        var rows = (items.Count + perRow - 1) / perRow;
        ImGui.SetCursorScreenPos(origin + new Vector2(0f, rows * (cell + gap)));
        ImGui.Dummy(Vector2.Zero);
    }

    private static void DrawCell(
        InventoryItem item,
        HashSet<(InventoryType Container, int Slot)> selection,
        float cell)
    {
        var key = (item.Container, item.SlotIndex);
        var isSelected = selection.Contains(key);

        using var cellId = ImRaii.PushId((int)item.Container * 1000 + item.SlotIndex);

        ImGui.InvisibleButton("##cell", new Vector2(cell, cell));
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var hovered = ImGui.IsItemHovered();

        if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
        {
            if (isSelected)
                selection.Remove(key);
            else
                selection.Add(key);
            isSelected = !isSelected;
        }

        var dl = ImGui.GetWindowDrawList();
        var rarity = Sheets.RarityColorU32(item.ItemId);

        dl.AddRectFilled(min, max, Hub.U32(Hub.Palette.Window), SlotRounding, ImDrawFlags.None);
        dl.AddRectFilled(min, max, WithAlpha(rarity, 0.07f), SlotRounding, ImDrawFlags.None);

        var iconId = Sheets.IconId(item.ItemId);
        if (iconId != 0)
        {
            var wrap = Plugin.Texture.GetFromGameIcon(new GameIconLookup(iconId, itemHq: item.IsHq)).GetWrapOrEmpty();
            if (!wrap.Handle.IsNull)
                dl.AddImage(wrap.Handle, min + new Vector2(1f, 1f), max - new Vector2(1f, 1f));
        }


        if (item.IsHq)
            CellText(dl, min + new Vector2(2f, 1f), SeIconChar.HighQuality.ToIconString());

        var ilvl = item.Ilvl.ToString();
        var ilvlSize = ImGui.CalcTextSize(ilvl);
        var ilvlPos = new Vector2(MathF.Max(min.X + 2f, max.X - ilvlSize.X - 3f), max.Y - ilvlSize.Y - 2f);
        dl.AddRectFilled(
            ilvlPos - new Vector2(2f, 1f),
            ilvlPos + ilvlSize + new Vector2(2f, 1f),
            Hub.U32(Hub.Alpha(Hub.Palette.Ground, 0.55f)),
            2f,
            ImDrawFlags.None);
        CellText(dl, ilvlPos, ilvl);

        // Green and blue gear is Expert Delivery material: a Grand Company pays seals for it, so the
        // bin is the worst of the available exits. White has no such alternative.
        if (item.CanTradeForSeals)
        {
            var bar = new Vector2(min.X + 2f, max.Y - 3f);
            dl.AddRectFilled(
                bar,
                new Vector2(min.X + (cell * 0.34f), max.Y - 1f),
                Hub.U32(ItemArt.Seals),
                1f,
                ImDrawFlags.None);
        }

        // Discarding a fully spiritbonded piece throws away the materia it would have yielded.
        if (item.Spiritbond >= 100)
        {
            dl.AddCircleFilled(new Vector2(max.X - 6f, min.Y + 6f), 3.5f, Hub.U32(ItemArt.Materia));
            dl.AddCircle(new Vector2(max.X - 6f, min.Y + 6f), 3.5f, Hub.U32(Hub.Alpha(Hub.Palette.Ground, 0.8f)), 0, 1f);
        }

        if (isSelected)
        {
            dl.AddRectFilled(min, max, Hub.U32(Hub.Alpha(Hub.Palette.Bad, 0.35f)), SlotRounding, ImDrawFlags.None);
            dl.AddRect(min, max, Hub.U32(Hub.Palette.Bad), SlotRounding, ImDrawFlags.None, 2.5f);
        }
        else if (hovered)
        {
            dl.AddRect(min, max, Hub.U32(Hub.Alpha(Hub.Palette.Gold, 0.65f)), SlotRounding, ImDrawFlags.None, 1.5f);
        }
        else
        {
            dl.AddRect(min, max, rarity, SlotRounding, ImDrawFlags.None, 2f);
        }

        if (Hub.TipDue())
            DrawTooltip(item, isSelected);
    }

    private static void DrawTooltip(InventoryItem item, bool isSelected)
    {
        using var tooltip = Hub.TipBody();
        ItemArt.RarityName(item);
        Hub.Inline($"{RarityName(item.Rarity)} · ilvl {item.Ilvl} · {item.Slot}", Hub.Tone.Muted);
        Hub.Inline($"{item.Container}:{item.SlotIndex}", Hub.Tone.Muted);
        if (item.CanTradeForSeals)
            Hub.Inline("Worth Grand Company seals: Expert Delivery beats the bin.", Hub.Tone.Info);
        if (item.Spiritbond >= 100)
            Hub.Inline("Spiritbond 100%: extract materia first.", Hub.Tone.Warn);
        Hub.Divider();
        Hub.Inline(isSelected ? "Click to unselect." : "Click to mark for discard.", Hub.Tone.Muted);
    }

    private static void CellText(ImDrawListPtr dl, Vector2 pos, string text)
    {
        dl.AddText(pos + new Vector2(1f, 1f), Hub.U32(Hub.Alpha(Hub.Palette.Ground, 0.9f)), text);
        dl.AddText(pos, Hub.U32(Hub.Palette.Text), text);
    }

    private static string RarityName(byte rarity) => rarity switch
    {
        1 => "Common",
        2 => "Uncommon",
        3 => "Rare",
        4 => "Relic",
        7 => "Aetherial",
        _ => $"Rarity {rarity}",
    };

    /// <summary>Replaces the alpha byte of an ImGui-packed ABGR color.</summary>
    private static uint WithAlpha(uint abgr, float alpha)
        => (abgr & 0x00FFFFFFu) | ((uint)(Math.Clamp(alpha, 0f, 1f) * 255f) << 24);
}
