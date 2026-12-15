using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;
using InventoryCleaner.Logic;
using InventoryCleaner.Models;
using XivHubPluginKit.UI;
using InventoryItem = InventoryCleaner.Models.InventoryItem;

namespace InventoryCleaner.Windows
{
    /// <summary>The Discard page: pick leftover gear on a grid of its icons, confirm, and destroy it.</summary>
    public partial class MainWindow
    {
        private List<InventoryItem> discardCandidates = new();
        private List<ProtectedItem> discardWithheld = new();
        private readonly HashSet<(InventoryType Container, int Slot)> discardSelection = new();
        private int discardIlvlCutoff;
        private bool discardArmed;
        private bool discardRunActive;
        private (int Done, int Failed, int Skipped)? discardSummary;

        private void RefreshDiscardCandidates()
        {
            var built = DiscardPlanner.Build(cfg);
            discardCandidates = built.Discardable;
            discardWithheld = built.Withheld;
            discardSelection.Clear();
            discardArmed = false;
            discardSummary = null;
        }

        private void DrawDiscardPage()
        {
            DrawHeader("Discard", "Destroy leftover gear for good. Nothing here is recoverable.");

            var dq = plugin.DiscardQueue;
            if (discardRunActive && !dq.IsRunning)
            {
                discardSummary = (dq.Done, dq.Failed, dq.Skipped);
                discardRunActive = false;
            }

            if (dq.IsRunning)
            {
                var handled = dq.Done + dq.Failed + dq.Skipped;
                var total = handled + dq.Pending;
                DrawRun("discard", dq.Current is { } c ? discardCandidates.FirstOrDefault(i => i.Container == c.Container && i.SlotIndex == c.Slot) : null, total > 0 ? (float)handled / total : 0f, $"{handled} of {total} handled", dq.Abort);
            }
            else if (discardSummary != null)
                DrawDiscardDone();
            else
                DrawDiscardPicker();
        }

        private void DrawDiscardPicker()
        {
            var markedSeals = discardCandidates.Count(i => i.CanTradeForSeals && discardSelection.Contains((i.Container, i.SlotIndex)));
            var sealWorthy = discardCandidates.Count(i => i.CanTradeForSeals);

            using (var row = Hub.Row("discard-figures", Hub.Justify.Between))
            {
                using (row.Item())
                {
                    Hub.Pill($"{discardCandidates.Count} eligible", Hub.Tone.Muted);
                    if (discardSelection.Count > 0)
                    {
                        Hub.Next();
                        Hub.Pill($"{discardSelection.Count} marked", Hub.Tone.Bad);
                    }
                    if (discardWithheld.Count > 0)
                    {
                        Hub.Next();
                        Hub.Pill($"{discardWithheld.Count} withheld", Hub.Tone.Info);
                        if (Hub.TipDue())
                            DrawWithheldTooltip();
                    }
                    if (sealWorthy > 0)
                    {
                        Hub.Next();
                        Hub.Pill($"{sealWorthy} worth seals", Hub.Tone.Info);
                        Hub.Tip("Green and blue gear can go to your Grand Company for Expert Delivery seals. White cannot.");
                    }
                }
                using (row.Item())
                    if (Hub.Secondary("Rescan"))
                        RefreshDiscardCandidates();
            }
            Hub.Hint("Equipped gear, anything a gearset uses, and your allowlist are never listed here.");

            DrawMarkTools();
            DiscardGrid.Draw(discardCandidates, discardSelection, cfg.DiscardCellScale, -DiscardFooterHeight(markedSeals));
            DrawDiscardConfirm(markedSeals);
        }

        /// <summary>Marking by item level, all of it or only the gear no Grand Company pays seals for.</summary>
        private void DrawMarkTools()
        {
            using var row = Hub.Row("mark-tools");
            using (row.Item())
            {
                ImGui.AlignTextToFramePadding();
                Hub.Inline("Mark everything up to ilvl");
            }
            using (row.Item())
            {
                ImGui.SetNextItemWidth(Hub.Px(110));
                ImGui.InputInt("##ilvlcutoff", ref discardIlvlCutoff);
                if (discardIlvlCutoff < 0)
                    discardIlvlCutoff = 0;
            }
            using (row.Item())
            {
                // Fully spiritbonded pieces are left out: bulk-marking them would silently throw away the
                // materia they are about to yield. They can still be picked by hand.
                if (Hub.Secondary("Mark"))
                    MarkUpTo(sealWorthyToo: true);
                Hub.Tip("Skips items at 100% spiritbond.");
            }
            using (row.Item())
            {
                // The one tier with nothing to recover: no seals, so the bin is genuinely its best exit.
                if (Hub.Secondary("Only white"))
                    MarkUpTo(sealWorthyToo: false);
                Hub.Tip("Same as Mark, but skips anything a Grand Company would pay seals for.");
            }
            using (row.Item())
                if (Hub.Quiet("Clear marks"))
                    discardSelection.Clear();
        }

        private void MarkUpTo(bool sealWorthyToo)
        {
            foreach (var item in discardCandidates)
                if (item.Ilvl <= discardIlvlCutoff && item.Spiritbond < 100 && (sealWorthyToo || !item.CanTradeForSeals))
                    discardSelection.Add((item.Container, item.SlotIndex));
        }

        /// <summary>Discard asks twice in place: the first press arms it and says what it destroys.</summary>
        private void DrawDiscardConfirm(int markedSeals)
        {
            if (!discardArmed)
            {
                if (Hub.Danger($"Discard {discardSelection.Count}", enabled: discardSelection.Count > 0))
                    discardArmed = true;
                return;
            }

            Hub.Text($"Destroy {discardSelection.Count} items. This cannot be undone.", Hub.Tone.Bad);
            if (markedSeals > 0)
                Hub.Text($"{markedSeals} of them would earn Grand Company seals through Expert Delivery.", Hub.Tone.Warn);

            using var row = Hub.Row("discard-confirm");
            using (row.Item())
                if (Hub.Danger("Destroy them"))
                    StartDiscard();
            using (row.Item())
                if (Hub.Quiet("Keep them"))
                    discardArmed = false;
        }

        /// <summary>Names what the protection rules held back, so an item missing from the grid is explainable rather than mysterious.</summary>
        private void DrawWithheldTooltip()
        {
            const int limit = 12;
            using var tip = Hub.TipBody();
            Hub.Inline("Held back as unrecoverable", Hub.Tone.Info);
            Hub.Divider();
            foreach (var withheld in discardWithheld.Take(limit))
            {
                ItemArt.RarityName(withheld.Item);
                Hub.Inline(withheld.Reason, Hub.Tone.Muted);
            }
            if (discardWithheld.Count > limit)
                Hub.Inline($"and {discardWithheld.Count - limit} more", Hub.Tone.Muted);
        }

        /// <summary>
        /// Room the grid leaves below itself. Arming the discard adds a warning line, and a second one when
        /// seal-worthy gear is marked, so the reservation grows with them or the confirm buttons fall off the
        /// bottom of the window.
        /// </summary>
        private float DiscardFooterHeight(int markedSeals)
        {
            if (!discardArmed)
                return FooterHeight;
            var warningLines = markedSeals > 0 ? 2f : 1f;
            return FooterHeight + (ImGui.GetTextLineHeightWithSpacing() * warningLines);
        }

        private void StartDiscard()
        {
            var selected = discardCandidates.Where(i => discardSelection.Contains((i.Container, i.SlotIndex))).ToList();
            discardArmed = false;
            if (selected.Count == 0)
                return;

            plugin.StartDiscard(selected);
            discardRunActive = true;
            discardSummary = null;
        }

        private void DrawDiscardDone()
        {
            var summary = discardSummary!.Value;
            using (var row = Hub.Row("discard-done"))
            {
                using (row.Item())
                    Hub.Pill($"{summary.Done} destroyed", Hub.Tone.Muted);
                if (summary.Failed > 0)
                    using (row.Item())
                        Hub.Pill($"{summary.Failed} failed", Hub.Tone.Bad);
                if (summary.Skipped > 0)
                    using (row.Item())
                        Hub.Pill($"{summary.Skipped} skipped", Hub.Tone.Muted);
            }
            if (Hub.Secondary("Back"))
                RefreshDiscardCandidates();
        }
    }
}
