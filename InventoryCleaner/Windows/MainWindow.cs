using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using FFXIVClientStructs.FFXIV.Client.Game;
using InventoryCleaner.Game;
using InventoryCleaner.Logic;
using InventoryCleaner.Models;
using XivHubPluginKit.Inventory;
using XivHubPluginKit.UI;
using InventoryItem = InventoryCleaner.Models.InventoryItem;

namespace InventoryCleaner.Windows
{
    /// <summary>
    /// The plugin's one window: a <see cref="Hub.Shell"/> with the Clean, Restock, Discard and Settings pages.
    /// Clean and Restock share the plan-run-done flow in this file; Discard and Settings have their own files.
    /// </summary>
    public partial class MainWindow : Window, IDisposable
    {
        private const int CleanPage = 0, RestockPage = 1, DiscardPage = 2, SettingsPage = 3;

        private enum UiState
        {
            Idle,
            Previewing,
            Running,
            Done,
        }

        private readonly Plugin plugin;
        private readonly Configuration cfg;

        private int page;
        private int lastPage = -1;
        private UiState state = UiState.Idle;
        private int lastRunMoved;
        private int lastRunFailed;
        private int lastRunKept;

        /// <summary>
        /// Occupancy of every container the current preview touches, captured when the preview is built. The
        /// rack figures must show the state the plan was made against, not a figure that drifts under the
        /// player while they read it.
        /// </summary>
        private Dictionary<InventoryType, (int Used, int Size)> previewUsage = new();

        private static readonly Hub.Column[] RackColumns =
        [
            Hub.Column.Stretch("Rack", 2f),
            Hub.Column.Number("Slots"),
            Hub.Column.Stretch("Fill", 3f) with { StartSort = Hub.SortStart.Descending },
        ];

        private static readonly Hub.Column[] PlanColumns =
        [
            Hub.Column.Fixed(30f),
            Hub.Column.Stretch("Item", 4f) with { Sortable = false },
            Hub.Column.Number("ilvl") with { Sortable = false },
            Hub.Column.Stretch("Why", 5f) with { Sortable = false },
        ];

        private static float RowIconSize => Hub.Px(26f);

        /// <summary>Room a scrolling table leaves for the action row beneath it.</summary>
        private static float FooterHeight => ImGui.GetFrameHeightWithSpacing() + (Hub.Space.Lg * 2f);

        public MainWindow(Plugin plugin, Configuration configuration) : base("InventoryCleaner###InventoryCleanerMain")
        {
            this.plugin = plugin;
            cfg = configuration;
            Size = new Vector2(820, 620);
            SizeCondition = ImGuiCond.FirstUseEver;
            SizeConstraints = new WindowSizeConstraints
            {
                MinimumSize = new Vector2(460, 420),
                MaximumSize = new Vector2(1600, 1400),
            };
        }

        public void Dispose() { }

        /// <summary>Opens the window straight into the discard picker with a fresh candidate list.</summary>
        public void OpenDiscard()
        {
            page = DiscardPage;
            lastPage = DiscardPage;
            RefreshDiscardCandidates();
            IsOpen = true;
        }

        /// <summary>Opens the window on its Settings page, for the plugin installer's settings button.</summary>
        public void OpenSettings()
        {
            page = SettingsPage;
            IsOpen = true;
            BringToFront();
        }

        public override void Draw()
        {
            Hub.Theme.FocusGlow();
            Hub.NavItem[] pages =
            [
                new(FontAwesomeIcon.Broom, "Clean"),
                new(FontAwesomeIcon.Undo, "Restock"),
                new(FontAwesomeIcon.TrashAlt, "Discard"),
                new(FontAwesomeIcon.Cog, "Settings"),
            ];
            var brand = new Hub.Brand(Plugin.Name, Plugin.PluginInterface.Manifest.AssemblyVersion.ToString(3));
            using (Hub.Shell("main", brand, pages, ref page))
            {
                if (page != lastPage)
                    OnPageOpened();
                lastPage = page;

                switch (page)
                {
                    case DiscardPage: DrawDiscardPage(); break;
                    case SettingsPage: DrawSettingsPage(); break;
                    default: DrawMovePage(page == RestockPage); break;
                }
            }
        }

        private void OnPageOpened()
        {
            if (page == DiscardPage)
                RefreshDiscardCandidates();
            else if (page == SettingsPage)
                RefreshGearsetJobs();
            // A plan made on the other page is not this page's plan.
            else if (state == UiState.Previewing && plugin.pendingReverse != (page == RestockPage))
            {
                plugin.PendingPreview = null;
                state = UiState.Idle;
            }
        }

        /// <summary>The page title, its one-line purpose, and the free bag slots every page's actions depend on.</summary>
        private static void DrawHeader(string title, string intro)
        {
            Hub.PageHeader(title, intro);
            var free = InventoryReader.FreeMainInventorySlots();
            Hub.Pill($"{free} bag slots free", free > 0 ? Hub.Tone.Muted : Hub.Tone.Warn);
        }

        // ---- Clean and Restock ----------------------------------------------------------------

        private void DrawMovePage(bool reverse)
        {
            DrawHeader(reverse ? "Restock" : "Clean", reverse
                ? "Pull gear your gearsets reference back out of your bags into the Armoury Chest."
                : "Move gear no gearset needs out of the Armoury Chest and into your bags.");

            if (state == UiState.Running && !plugin.MoveQueue.IsRunning)
                TransitionToDone();

            switch (state)
            {
                case UiState.Idle:
                    DrawIdle(reverse);
                    break;
                case UiState.Previewing:
                    DrawPreviewing();
                    break;
                case UiState.Running:
                    DrawRunning();
                    break;
                case UiState.Done:
                    DrawDone();
                    break;
            }
        }

        private void DrawIdle(bool reverse)
        {
            var blocked = !reverse && InventoryReader.FreeMainInventorySlots() <= 0;
            if (blocked)
                Hub.Notice(Hub.Tone.Warn, "Your bags are full, so there is nowhere to move gear to.");

            DrawArmouryOverview();
            if (Hub.Primary(reverse ? "Plan restock" : "Plan clean", enabled: !blocked))
                BuildPreview(reverse ? ReversePlanner.Plan(cfg) : CleanPlanner.Plan(cfg), reverse);
        }

        /// <summary>
        /// The Armoury Chest as it stands: one row per rack with its fill gauge, fullest first, which is both
        /// the answer to "where is my space going" and the order a clean works through.
        /// </summary>
        private void DrawArmouryOverview()
        {
            var usage = InventoryReader.ArmouryUsage();
            var used = usage.Sum(r => r.Value.Used);
            var size = usage.Sum(r => r.Value.Size);

            using (var row = Hub.Row("armoury-figures"))
            {
                using (row.Item())
                    Hub.Pill($"{used} of {size} armoury slots used", used >= size ? Hub.Tone.Warn : Hub.Tone.Muted);
                using (row.Item())
                    Hub.Pill($"{GearsetReader.All().Count()} gearsets", Hub.Tone.Good);
            }

            using var card = Hub.Card("racks", padding: Hub.Space.Sm);
            using var t = Hub.Table("racks", RackColumns, height: MathF.Max(Hub.Px(160), ImGui.GetContentRegionAvail().Y - FooterHeight));
            if (!t.Open)
                return;

            static float Fill((int Used, int Size) u) => u.Size > 0 ? (float)u.Used / u.Size : 0f;
            IEnumerable<KeyValuePair<InventoryType, (int Used, int Size)>> racks = t.SortColumn switch
            {
                0 => usage.OrderBy(kv => EquipSlotExtensions.ContainerName(kv.Key)),
                1 => usage.OrderBy(kv => kv.Value.Used),
                _ => usage.OrderBy(kv => Fill(kv.Value)).ThenByDescending(kv => (int)kv.Key),
            };
            if (!t.SortAscending)
                racks = racks.Reverse();

            foreach (var rack in racks)
            {
                var fill = Fill(rack.Value);
                t.Row();
                t.Text(EquipSlotExtensions.ContainerName(rack.Key));
                t.Number($"{rack.Value.Used}/{rack.Value.Size}", Hub.Tone.Muted);
                if (t.Cell())
                    Hub.Progress(fill, tone: fill >= 0.9f ? Hub.Tone.Warn : Hub.Tone.Default);
            }
        }

        private void BuildPreview(List<MovePlan> plans, bool reverse)
        {
            plugin.PendingPreview = plans;
            plugin.pendingReverse = reverse;
            previewUsage = plans
                .Select(p => p.Item.Container)
                .Distinct()
                .ToDictionary(c => c, InventoryScan.ContainerUsage);
            state = UiState.Previewing;
        }

        private void DrawPreviewing()
        {
            var plans = plugin.PendingPreview;
            if (plans == null)
            {
                state = UiState.Idle;
                return;
            }

            var moveCount = plans.Count(p => !Plugin.IsKept(p.Reason));
            var keptCount = plans.Count - moveCount;
            var free = InventoryReader.FreeMainInventorySlots();
            var overflow = !plugin.pendingReverse && moveCount > free;

            using (var row = Hub.Row("plan-figures"))
            {
                using (row.Item())
                    Hub.Pill($"{moveCount} to move", Hub.Tone.Info);
                if (keptCount > 0)
                    using (row.Item())
                        Hub.Pill($"{keptCount} staying", Hub.Tone.Good);
                if (overflow)
                    using (row.Item())
                        Hub.Pill($"{moveCount - free} will not fit", Hub.Tone.Warn);
            }
            if (overflow)
                Hub.Hint("The run stops when your bags fill. Fullest racks go first, so the space you get back is where it was tightest.");

            DrawPlanTable(plans);

            using var actions = Hub.Row("plan-actions");
            using (actions.Item())
                if (Hub.Primary(plugin.pendingReverse ? "Restock" : "Clean", enabled: !plugin.MoveQueue.IsRunning))
                    StartMoves(plans, keptCount);
            using (actions.Item())
                if (Hub.Quiet("Cancel"))
                {
                    plugin.PendingPreview = null;
                    state = UiState.Idle;
                }
        }

        private void StartMoves(List<MovePlan> plans, int keptCount)
        {
            plugin.PendingPreview = null;
            if (!plugin.pendingReverse && InventoryReader.FreeMainInventorySlots() <= 0)
            {
                state = UiState.Idle;
                return;
            }

            plugin.MoveQueue.Enqueue(plans.Where(p => !Plugin.IsKept(p.Reason)).ToList(), plugin.pendingReverse);
            lastRunKept = keptCount;
            state = UiState.Running;
        }

        /// <summary>
        /// The plan, grouped into the racks it will be worked through. Each group's band carries the
        /// occupancy that decided its position: fullest rack first, because that is the one whose space the
        /// run is trying to buy back.
        /// </summary>
        private void DrawPlanTable(IReadOnlyList<MovePlan> plans)
        {
            using var card = Hub.Card("plan", padding: Hub.Space.Sm);
            using var t = Hub.Table("plan", PlanColumns, height: MathF.Max(Hub.Px(160), ImGui.GetContentRegionAvail().Y - FooterHeight));
            if (!t.Open)
                return;

            var open = true;
            InventoryType? group = null;
            foreach (var plan in plans)
            {
                if (group != plan.Item.Container)
                {
                    group = plan.Item.Container;
                    previewUsage.TryGetValue(group.Value, out var usage);
                    open = t.Group(EquipSlotExtensions.ContainerName(group.Value), usage.Size > 0 ? $"{usage.Used}/{usage.Size}" : null);
                }
                if (open)
                    PlanRow(t, plan);
            }
        }

        private static void PlanRow(Hub.TableScope t, MovePlan plan)
        {
            // Kept rows recede: they are in the plan only to say why they stay.
            using var alpha = ImRaii.PushStyle(ImGuiStyleVar.Alpha, 0.6f, Plugin.IsKept(plan.Reason));
            using var id = ImRaii.PushId((int)plan.Item.Container * 1000 + plan.Item.SlotIndex);
            t.Row();
            if (t.Cell())
                ItemArt.ItemIcon(plan.Item.ItemId, plan.Item.IsHq, RowIconSize);
            if (t.Cell())
                ItemArt.RarityName(plan.Item);
            t.Number(plan.Item.Ilvl.ToString());
            t.Text(plan.WhyText, ReasonTone(plan.Reason));
        }

        private static Hub.Tone ReasonTone(DecisionReason r) => r switch
        {
            DecisionReason.Kept_Allowlist => Hub.Tone.Info,
            DecisionReason.Kept_Equipped or DecisionReason.Kept_GearsetRef or DecisionReason.Kept_Upgrade
                or DecisionReason.Moved_ReverseGearsetRef => Hub.Tone.Good,
            _ => Hub.Tone.Default,
        };

        private void DrawRunning()
        {
            var mq = plugin.MoveQueue;
            var total = mq.Done + mq.Pending + mq.Failed;
            DrawRun("moves", mq.Current?.Item, total > 0 ? (float)mq.Done / total : 0f, $"{mq.Done} of {total} moved", plugin.MoveQueue.Abort);
        }

        /// <summary>A queue at work: the item in hand, the progress, and Stop.</summary>
        private static void DrawRun(string id, InventoryItem? current, float fraction, string figure, Action stop)
        {
            using var card = Hub.Card("run-" + id);
            using (var row = Hub.Row("run-row-" + id, Hub.Justify.Between))
            {
                using (row.Item())
                {
                    if (current != null)
                    {
                        ItemArt.ItemIcon(current.ItemId, current.IsHq, RowIconSize);
                        Hub.Next();
                        Hub.Inline(ItemArt.Label(current));
                    }
                    else
                        Hub.Text("Finishing up.", Hub.Tone.Muted);
                }
                using (row.Item())
                    if (Hub.Secondary("Stop"))
                        stop();
            }
            Hub.Progress(fraction, null, figure);
        }

        private void DrawDone()
        {
            using (var row = Hub.Row("done-figures"))
            {
                using (row.Item())
                    Hub.Pill($"{lastRunMoved} moved", Hub.Tone.Good);
                if (lastRunKept > 0)
                    using (row.Item())
                        Hub.Pill($"{lastRunKept} stayed", Hub.Tone.Muted);
                if (lastRunFailed > 0)
                    using (row.Item())
                        Hub.Pill($"{lastRunFailed} failed", Hub.Tone.Bad);
            }

            using var actions = Hub.Row("done-actions");
            using (actions.Item())
                if (Hub.Secondary("Back"))
                    state = UiState.Idle;
            if (lastRunMoved > 0)
                using (actions.Item())
                    if (Hub.Danger("Discard leftovers"))
                    {
                        state = UiState.Idle;
                        OpenDiscard();
                    }
        }

        private void TransitionToDone()
        {
            var mq = plugin.MoveQueue;
            lastRunMoved = mq.Done;
            lastRunFailed = mq.Failed;
            state = UiState.Done;
        }
    }
}
