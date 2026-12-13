using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using InventoryCleaner.Game;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using XivHubPluginKit.UI;

namespace InventoryCleaner.Windows
{
    /// <summary>The Settings page: what a clean keeps, the jobs whose upgrades count, the allowlist, the discard picker, and the shared appearance.</summary>
    public partial class MainWindow
    {
        private const int MaxSuggestions = 10;

        private string allowlistSearch = string.Empty;
        private string lastSearched = string.Empty;
        private List<(uint ItemId, string Name)> suggestions = new();
        private ExcelSheet<Item>? itemSheet;

        // Distinct ClassJob ids that currently have a saved gearset; refreshed when the page opens.
        private List<uint> gearsetJobs = new();

        private static readonly Hub.Column[] AllowlistColumns =
        [
            Hub.Column.Stretch("Item", 3f),
            Hub.Column.Number("Item ID"),
            Hub.Column.Fixed(90f),
        ];

        private void RefreshGearsetJobs()
            => gearsetJobs = GearsetReader.All()
                .Select(g => g.ClassJob)
                .Distinct()
                .OrderBy(j => j)
                .ToList();

        private void DrawSettingsPage()
        {
            Hub.PageHeader("Settings", "What a clean keeps, and how the discard picker behaves.");
            using (var cols = Hub.Columns("settings", Hub.Track.Settings(), Hub.Track.Settings()))
            {
                cols.Next();
                DrawKeepSettings();
                DrawDiscardSettings();
                cols.Next();
                DrawUpgradeJobs();
                DrawAllowlist();
            }

            using (var fold = Hub.Collapsible("appearance", "Appearance", "Shared with every XivHub plugin"))
                if (fold.Open)
                    Hub.ThemeEditor();
        }

        private void DrawKeepSettings()
        {
            using var s = Hub.SettingsGroup("keep", "What a clean keeps");
            if (s.Switch("Keep equipped items", "Gear you are wearing never moves.", ref cfg.KeepEquipped))
                cfg.Save();
            if (s.Switch("Keep gearset items", "Gear any saved gearset uses for the slot stays.", ref cfg.KeepGearsetRef))
                cfg.Save();
            if (s.Switch("Keep upgrades", "Gear above an enabled job's gearset stays as an upgrade.", ref cfg.KeepUpgrade))
                cfg.Save();
            using (ImRaii.Disabled(!cfg.KeepUpgrade))
            {
                if (s.Number("Upgrade margin", "Kept when ilvl is above the gearset's best plus this.", ref cfg.UpgradeMarginIlvl, 1, 5))
                    cfg.Save();
                if (s.Switch("Move \"All Classes\" gear", "Gear every combat job can wear moves instead of counting as an upgrade.", ref cfg.MoveAllClassesGear,
                        "One levelling job otherwise keeps the whole pile. Equipped, gearset and allowlist items are still kept."))
                    cfg.Save();
            }
            if (s.Switch("Move gear in unused slots", "Gear in slots no gearset uses moves too.", ref cfg.MoveNoGearsetRef,
                    "When off, gear in a slot no gearset uses stays where it is and is left out of the plan."))
                cfg.Save();
        }

        private void DrawDiscardSettings()
        {
            using var s = Hub.SettingsGroup("discard", "Discard picker");
            if (s.Slider("Icon size", "The grid's cells, in lines of text.", ref cfg.DiscardCellScale, 2f, 8f, "0.0", " lines"))
                cfg.Save();
            if (s.Number("Confirmation delay", "Milliseconds between discards.", ref cfg.DiscardConfirmDelayMs, 50, 250, 200, 5000,
                    "Raise it if confirmations are missed."))
                cfg.Save();
        }

        /// <summary>The jobs whose gearsets an upgrade is measured against; a dimmed job's upgrades are not kept.</summary>
        private void DrawUpgradeJobs()
        {
            using var card = Hub.Card("upgrade-jobs");
            Hub.Section("Keep upgrades for jobs");
            Hub.Hint("Click a job to toggle it. A dimmed job's upgrades are not kept.");

            if (gearsetJobs.Count == 0)
            {
                Hub.Text("No saved gearsets found. Open the Gear Set list, then refresh.", Hub.Tone.Muted);
                if (Hub.SmallButton("Refresh##nojobs"))
                    RefreshGearsetJobs();
                return;
            }

            using (var row = Hub.Row("job-tools"))
            {
                using (row.Item())
                    if (Hub.SmallButton("All"))
                    {
                        cfg.DisabledUpgradeJobs.Clear();
                        cfg.Save();
                    }
                using (row.Item())
                    if (Hub.SmallButton("None"))
                    {
                        cfg.DisabledUpgradeJobs = gearsetJobs.Distinct().ToList();
                        cfg.Save();
                    }
                using (row.Item())
                    if (Hub.SmallButton("Refresh"))
                        RefreshGearsetJobs();
            }

            var iconSize = ImGui.GetTextLineHeight() * 1.9f;
            for (var i = 0; i < gearsetJobs.Count; i++)
            {
                var job = gearsetJobs[i];
                var enabled = !cfg.DisabledUpgradeJobs.Contains(job);
                if (i > 0)
                    Hub.Next(Hub.Space.Xs);
                using var id = ImRaii.PushId((int)job);
                if (JobToggle(job, enabled, iconSize))
                    ToggleUpgradeJob(job);
                if (Hub.TipDue())
                {
                    var name = Sheets.JobName(job);
                    Hub.Tip($"{(name.Length > 0 ? name : Sheets.JobAbbrev(job))}: upgrades {(enabled ? "kept" : "not kept")}");
                }
            }
        }

        /// <summary>A job's game icon as a toggle, dimmed while off; its abbreviation when the icon has not loaded.</summary>
        private static bool JobToggle(uint job, bool enabled, float size)
        {
            var wrap = Plugin.Texture.GetFromGameIcon(Sheets.JobIconId(job)).GetWrapOrEmpty();
            if (wrap.Size.X > 0)
            {
                Hub.Place(new Vector2(size + ImGui.GetStyle().FramePadding.X * 2f));
                var tint = enabled ? Vector4.One : Hub.Alpha(Vector4.One, 0.3f);
                return ImGui.ImageButton(wrap.Handle, new Vector2(size, size), Vector2.Zero, Vector2.One, 1, Vector4.Zero, tint);
            }

            var abbrev = Sheets.JobAbbrev(job);
            return Hub.Button(abbrev.Length > 0 ? abbrev : job.ToString(), enabled ? Hub.ButtonKind.Secondary : Hub.ButtonKind.Quiet);
        }

        private void ToggleUpgradeJob(uint job)
        {
            if (!cfg.DisabledUpgradeJobs.Remove(job))
                cfg.DisabledUpgradeJobs.Add(job);
            cfg.Save();
        }

        // ---- Allowlist ----------------------------------------------------------------------

        private void DrawAllowlist()
        {
            using var card = Hub.Card("allowlist");
            Hub.Section("Allowlist");
            Hub.Hint("Items here are never moved or offered for discard, whatever the other rules say.");

            itemSheet ??= Sheets.ItemSheetOrNull;
            Hub.Search("allowlistSearch", "Add an item by name", ref allowlistSearch, ImGui.GetContentRegionAvail().X, 64);
            RefreshSuggestions();
            for (var i = 0; i < suggestions.Count; i++)
            {
                var (itemId, name) = suggestions[i];
                if (Hub.ListItem($"##sug{itemId}", name, $"Item ID {itemId}"))
                {
                    AddAllowlist(itemId);
                    allowlistSearch = string.Empty;
                    suggestions.Clear();
                }
            }

            var current = cfg.AllowlistItemIds ?? new List<uint>();
            if (current.Count == 0)
            {
                Hub.Text("Nothing allowlisted yet.", Hub.Tone.Muted);
                return;
            }

            using var t = Hub.Table("allowlist", AllowlistColumns);
            if (!t.Open)
                return;
            IEnumerable<uint> rows = t.SortColumn == 1 ? current.OrderBy(id => id) : current.OrderBy(Sheets.Name);
            if (!t.SortAscending)
                rows = rows.Reverse();
            foreach (var itemId in rows.ToList())
            {
                using var id = ImRaii.PushId((int)itemId);
                var name = Sheets.Name(itemId);
                t.Row();
                t.Text(name.Length > 0 ? name : "Unknown item", name.Length > 0 ? Hub.Tone.Default : Hub.Tone.Muted);
                t.Number(itemId.ToString());
                if (t.Cell() && Hub.SmallButton("Remove"))
                    RemoveAllowlist(itemId);
            }
        }

        private void RefreshSuggestions()
        {
            if (allowlistSearch == lastSearched)
                return;
            lastSearched = allowlistSearch;
            suggestions.Clear();
            if (itemSheet == null || allowlistSearch.Length == 0)
                return;

            var existing = cfg.AllowlistItemIds ?? new List<uint>();
            foreach (var row in itemSheet)
            {
                var rowName = row.Name.ToString();
                if (rowName.Length == 0 || !rowName.Contains(allowlistSearch, StringComparison.OrdinalIgnoreCase) || existing.Contains(row.RowId))
                    continue;
                suggestions.Add((row.RowId, rowName));
                if (suggestions.Count >= MaxSuggestions)
                    break;
            }
        }

        private void AddAllowlist(uint itemId)
        {
            cfg.AllowlistItemIds ??= new List<uint>();
            if (cfg.AllowlistItemIds.Contains(itemId))
                return;
            cfg.AllowlistItemIds.Add(itemId);
            cfg.Save();
        }

        private void RemoveAllowlist(uint itemId)
        {
            if (cfg.AllowlistItemIds?.Remove(itemId) == true)
                cfg.Save();
        }
    }
}
