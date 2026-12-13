# Working notes

## Current state

The window is on the XivHub UI library (`Hub`, `~/dev/XivHubPluginKit/UI/STYLE-GUIDE.md`): a `Hub.Shell`
with Clean, Restock, Discard and Settings pages; the settings window is gone, and the plugin installer's
settings button opens the Settings page. `Windows/ItemArt.cs` holds what is drawn by hand: item icons,
rarity-coloured names, and the seals and materia colours the discard grid marks items with. The in-game
checks below are owed on the published build.

## In-game checks owed

Turn on Layout check in Settings, Appearance, first; nothing should be outlined in red on any page.

- Every page opens. Drag the window to its minimum size and back at Comfortable and at Dense: the sidebar
  folds to icons under 560 px, the rack and plan tables keep their headers, the discard grid reflows.
- Clean: the rack table opens fullest first and sorts by every column; a rack at 90% or more shows an
  amber gauge. Plan clean, read the plan grouped by rack (each band folds), Clean, watch the run card
  with Stop, then Done with Back and Discard leftovers.
- Restock: the same flow. A plan made on Clean is dropped on switching to Restock, and the other way.
- Discard: the grid's tooltips after a second's hover (name in rarity colour, seals and materia lines),
  click to mark, Mark / Only white / Clear marks, the withheld pill's tooltip, Discard then Destroy them
  or Keep them, the run card, the done pills and Back. With items marked and seal-worthy gear among
  them, the confirm buttons stay on screen.
- Settings: every switch and number saves at once (there is no Save button any more); upgrade margin
  and All Classes grey out while Keep upgrades is off; job icons toggle and dim; the allowlist search
  adds an item and Remove takes it out; the theme editor under Appearance.
