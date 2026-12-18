using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace Tuck.Mod;

internal static partial class DragAmounts
{
    [HarmonyPostfix, HarmonyPatch(typeof(ItemMultiSelectHandler), "OnEventPress")]
    private static void RememberGrid(ItemMultiSelectHandler __instance, ISet<KeyCode> keysPressed)
    {
        if (_options == null || !keysPressed.Contains(__instance.key)) return;
        _gridPress = null;
        // PendingBand excludes item clicks and UI drags, but can start outside any inventory.
        if (ModReflect.Get(__instance, "state").ToString() != "PendingBand") return;
        var press = ModReflect.Get<Vector3>(__instance, "pressPosition");
        var hit = RenderHandler.RaycastElement<GameInventory>(press);
        if (hit is PixelElement view)
            _gridPress = GridPress.At(__instance, hit, view.rectTransform.InverseTransformPoint(press));
    }

    // Let the game decide when the press crosses the drag threshold.
    [HarmonyPrefix, HarmonyPatch(typeof(ItemMultiSelectHandler), "UpdateBand")]
    private static bool ExpandBand() => _gridPress?.Update(CurrentExpansion) != true;

    internal sealed class GridPress(ItemMultiSelectHandler group, GameInventory source)
    {
        private Band? _band;

        internal static GridPress? At(ItemMultiSelectHandler group, GameInventory? hit, Vector2 local)
        {
            int size = UISettings.current.gridSize;
            int x = Mathf.FloorToInt(local.x / size), y = Mathf.FloorToInt(-local.y / size);
            return hit switch
            {
                GameGridInventory grid when grid.inventoryShape.Get(x, y) == 0 => new(group, grid),
                GameGridScrollableInventory scroll when x >= 0 && x < scroll.width && y >= 0 && y < scroll.GetVisibleHeight()
                    => new(group, scroll),
                _ => null
            };
        }

        internal IEnumerable<GameItem> MovableItems() => source.childItems.Where(item => Eligible(item, source));

        internal void Resume()
        {
            if (_band == null) return;
            ModReflect.Call(group, "PruneSelection");
            if (!group.IsGroupDragging) return;
            _band.Restore(group);
            _band = null;
            ModReflect.Call(group, "UpdateBand", Input.mousePosition);
        }

        internal bool Update(Expansion expansion)
        {
            if (expansion == Expansion.Original) { Resume(); return false; }
            if (_band != null) return true;
            var state = ModReflect.Get(group, "state");
            if (state.ToString() != "Banding" || group != ItemMultiSelectHandler.current || !group.enabled) return false;
            var items = MovableItems().OfType<GameItemElement>().Where(Visible).ToList();
            if (items.Count == 0) return false;

            _band = new Band(state, Band.OpenWindows(items, WindowsHandler.current.visibleWindows));
            ModReflect.Call(group, "HideBand");
            FillSelection(group, items);
            ModReflect.Call(group, "StartGroupDrag");
            var press = ModReflect.Get<Vector3>(group, "pressPosition");
            Vector2 origin = RenderHandler.current.overlayRoot.rectTransform.InverseTransformPoint(press);
            var offsets = Offsets(group);
            foreach (var item in Items(group)) offsets[item] = HomePosition(item) - origin;
            return true;
        }
    }

    internal sealed class Band(object state, IEnumerable<PixelWindow> windows)
    {
        // StartGroupDrag hides the windows of picked-up items, including open bags inside the source.
        private readonly (PixelWindow Window, Vector2 Position, int Order)[] _windows = windows
            .Select(w => (w, (Vector2)w.rectTransform.position, w.rectTransform.GetSiblingIndex())).ToArray();

        internal static IEnumerable<PixelWindow> OpenWindows(IEnumerable<GameItem> items, IEnumerable<PixelWindow> visible) =>
            visible.Where(w => BelongsTo(w, items));

        private static bool BelongsTo(PixelWindow window, IEnumerable<GameItem> items) =>
            items.Any(item => item.contentWindow == window || item.examineWindow == window);

        internal void Restore(ItemMultiSelectHandler group)
        {
            // Keep the original press and visibility cache intact for the game's multi-window selection.
            ModReflect.Call(group, "RestoreGhosts");
            var remaining = Items(group);
            var reopen = _windows.Where(w => w.Window.handler != null && !w.Window.isLocked && !w.Window.IsVisible()
                && BelongsTo(w.Window, remaining)).OrderBy(w => w.Order).ToArray();
            ModReflect.Call(group, "ClearSelection");
            ModReflect.Call(group, "ClearDropTarget");
            ModReflect.Set(group, "state", state);
            foreach (var entry in reopen) entry.Window.Show(entry.Position);
            // Show brings windows forward, so restore their stacking order after the last Show.
            foreach (var entry in reopen) entry.Window.rectTransform.SetSiblingIndex(entry.Order);
        }
    }
}
