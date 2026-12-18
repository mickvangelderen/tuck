using System.Reflection;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace Tuck.Mod.Tests;

[CollectionDefinition("Drag amounts", DisableParallelization = true)]
public class DragAmountsCollection { }

[Collection("Drag amounts")]
public class DragAmountsTests : IDisposable
{
    private readonly UISettings _previousSettings = UISettings.current;

    public DragAmountsTests()
    {
        UISettings.current = (UISettings)RuntimeHelpers.GetUninitializedObject(typeof(UISettings));
        UISettings.current.gridSize = 16;
    }

    public void Dispose() => UISettings.current = _previousSettings;

    [Fact]
    public void EmptyCellDragUsesOnlyMovableItemsFromThePressedGrid()
    {
        var bolt = new Item("bolt");
        var nut = new Item("nut");
        var pinned = new Item("bolt");
        pinned.EnableTag(ItemPinHelper.PINNED_TAG);
        var locked = new Item("locked") { mayInventoryRemoveItemFunc = (_, _) => false };
        var source = Grid(bolt, nut, pinned, locked);
        var group = BandHandler();
        var press = Assert.IsType<DragAmounts.GridPress>(DragAmounts.GridPress.At(group, source, new(72, -8)));
        Assert.False(press.Update(DragAmounts.Expansion.Matching)); // Still below the drag threshold.

        var other = Grid(new Item("bolt"), new Item("wire"));
        ModReflect.Get<List<GameInventory>>(group, "bandInventories").AddRange([source, other]);
        ModReflect.Set(group, "state", Enum.Parse(ModReflect.Get(group, "state").GetType(), "Banding"));
        Assert.Equal([bolt, nut], press.MovableItems());
    }

    [Fact]
    public void PressOutsideUsableGridCellsCannotPromoteASelection()
    {
        var group = BandHandler();
        var grid = Grid(new Item("bolt"));
        ModReflect.Set(grid, "inventoryShape", new GridShapeBuilder().SetData([0, 1, 0, 0], 2).SetDataOutside(1));
        Assert.Null(DragAmounts.GridPress.At(group, null, default));
        Assert.Null(DragAmounts.GridPress.At(group, grid, new(-1, -8)));
        Assert.Null(DragAmounts.GridPress.At(group, grid, new(24, -8))); // Cutout
        Assert.NotNull(DragAmounts.GridPress.At(group, grid, new(24, -24)));

        var scroll = (GameGridScrollableInventory)RuntimeHelpers.GetUninitializedObject(typeof(GameGridScrollableInventory));
        ModReflect.Set(scroll, "width", 2);
        ModReflect.Set(scroll, "heightPixels", 32);
        Assert.NotNull(DragAmounts.GridPress.At(group, scroll, new(31, -31)));
        Assert.Null(DragAmounts.GridPress.At(group, scroll, new(33, -8))); // Scrollbar
        Assert.Null(DragAmounts.GridPress.At(group, scroll, new(8, -32)));
    }

    [Fact]
    public void BandRemembersOnlyOpenWindowsBelongingToPickedUpItems()
    {
        var bag = new Item("bag");
        var other = new Item("other");
        var content = (PixelWindow)RuntimeHelpers.GetUninitializedObject(typeof(PixelWindow));
        var examine = (PixelWindow)RuntimeHelpers.GetUninitializedObject(typeof(PixelWindow));
        var unrelated = (PixelWindow)RuntimeHelpers.GetUninitializedObject(typeof(PixelWindow));
        ModReflect.Set(bag, "contentWindow", content);
        ModReflect.Set(bag, "examineWindow", examine);
        ModReflect.Set(other, "contentWindow", unrelated);

        Assert.Equal([content], DragAmounts.Band.OpenWindows([bag], [content, unrelated]));
        Assert.Equal([content, examine], DragAmounts.Band.OpenWindows([bag], [content, unrelated, examine]));
    }

    [Fact]
    public void SwitchingModifiersKeepsTheOriginalBandUntilRestored()
    {
        var group = BandHandler();
        var press = new Vector3(109, 248, 0);
        ModReflect.Set(group, "pressPosition", press);
        var banding = Enum.Parse(ModReflect.Get(group, "state").GetType(), "Banding");
        var band = new DragAmounts.Band(banding, []);
        ModReflect.Set(group, "state", Enum.Parse(banding.GetType(), "GroupDragging"));
        ModReflect.Set(group, "hoverInventory", Grid(new Item("wire")));
        ModReflect.Set(group, "precisePlacementActive", true);

        // Stand in for Unity starting the group drag, then change keys with the pointer stationary.
        var drag = new DragAmounts.GridPress(group, Grid());
        var saved = typeof(DragAmounts.GridPress).GetField("_band", BindingFlags.Instance | BindingFlags.NonPublic)!;
        saved.SetValue(drag, band);
        Assert.True(drag.Update(DragAmounts.Expansion.Inventory));
        Assert.True(drag.Update(DragAmounts.Expansion.Matching));
        Assert.Same(band, saved.GetValue(drag));
        band.Restore(group);

        Assert.Equal(banding, ModReflect.Get(group, "state"));
        Assert.Equal(press, ModReflect.Get<Vector3>(group, "pressPosition"));
        Assert.Null(ModReflect.Get(group, "hoverInventory"));
        Assert.False(ModReflect.Get<bool>(group, "precisePlacementActive"));
    }

    private static ItemMultiSelectHandler BandHandler()
    {
        var group = (ItemMultiSelectHandler)RuntimeHelpers.GetUninitializedObject(typeof(ItemMultiSelectHandler));
        foreach (var field in typeof(ItemMultiSelectHandler).GetFields(BindingFlags.Instance | BindingFlags.NonPublic))
            if (field.IsInitOnly && field.FieldType.IsGenericType)
                field.SetValue(group, Activator.CreateInstance(field.FieldType));
        ModReflect.Set(group, "state", Enum.Parse(ModReflect.Get(group, "state").GetType(), "PendingBand"));
        return group;
    }

    private static GameItemElement DraggedItem(GridShape source)
    {
        var item = (GameItemElement)RuntimeHelpers.GetUninitializedObject(typeof(GameItemElement));
        item.parentInventory = Grid();
        item.modifiedShape = source;
        ModReflect.Set(item, "tempShape", new GridShapeBuilder(source));
        return item;
    }

    private static Vector2 Center(GridShape shape) => new(
        (shape.minX + shape.globalWidth / 2f) * UISettings.current.gridSize,
        -(shape.minY + shape.globalHeight / 2f) * UISettings.current.gridSize);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ItemJoiningATurnedGroupAfterScrollingMatchesNativeFormationPlacement(int turns)
    {
        var group = BandHandler();
        ModReflect.Set(group, "formationTurns", turns);
        var anchor = DraggedItem(new GridShapeBuilder(2, 1).SetDataFill(1).SetTransform(2, 1, false, 1));
        var added = DraggedItem(new GridShapeBuilder().SetData([1, 1, 0, 0, 1, 1], 3).SetTransform(4, 3, true, 3));
        added.parentInventory = anchor.parentInventory;

        var scroll = new Vector2(0, 3 * UISettings.current.gridSize);
        var (delta, orientation) = DragAmounts.JoiningGhost(added.modifiedShape,
            Center(added.modifiedShape) + scroll, Center(anchor.modifiedShape) + scroll, turns);
        var placedAnchor = (GridShape)ModReflect.Call(group, "FormationShape", anchor, 10, 10);
        var placedItem = (GridShape)ModReflect.Call(group, "FormationShape", added, 10, 10);
        Assert.Equal(Center(placedItem), Center(placedAnchor) + delta);
        Assert.Equal(placedItem.orientation, orientation);
        Assert.True(placedItem.flipped);
        Assert.Equal(3, added.modifiedShape.orientation);
    }

    [Fact]
    public void TurnedGroupFitsAtAnEdgeButNotOneCellFurtherOut()
    {
        var group = BandHandler();
        ModReflect.Set(group, "formationTurns", 1);
        var target = Grid();
        ModReflect.Set(target, "inventoryShape", new GridShapeBuilder(8, 8).SetDataFill(0).SetDataOutside(1));
        var anchor = DraggedItem(new GridShapeBuilder(1, 1).SetDataFill(1).SetPosition(1, 1));
        var added = DraggedItem(new GridShapeBuilder(1, 2).SetDataFill(1).SetPosition(1, 3));
        added.parentInventory = anchor.parentInventory;
        var (delta, _) = DragAmounts.JoiningGhost(added.modifiedShape,
            Center(added.modifiedShape), Center(anchor.modifiedShape), 1);
        Assert.Equal(new Vector2(40, 0), delta);
        GridShape Place(GameItemElement item, int x) => (GridShape)ModReflect.Call(group, "FormationShape", item, x, 4);
        Assert.True(target.CheckShapePlacement(anchor, Place(anchor, 3), []));
        Assert.True(target.CheckShapePlacement(added, Place(added, 3), []));
        Assert.True(target.CheckShapePlacement(anchor, Place(anchor, 4), []));
        Assert.False(target.CheckShapePlacement(added, Place(added, 4), []));
    }

    [Fact]
    public void MovingOnThePromotionFrameDoesNotLeaveTheGroupBehindThePointer()
    {
        var handler = (ItemMouseDragHandler)RuntimeHelpers.GetUninitializedObject(typeof(ItemMouseDragHandler));
        var item = DraggedItem(new GridShapeBuilder(2, 1).SetDataFill(1));
        var group = BandHandler();
        var offsets = ModReflect.Get<Dictionary<GameItemElement, Vector2>>(group, "dragOffsets");
        offsets[item] = new Vector2(-32, 0); // StartGroupDrag runs before this frame's mouse movement.

        new DragAmounts.SingleDrag(handler, item).SetGroupAnchor(group);

        Assert.Equal(Vector2.zero, offsets[item]);
    }

    [Fact]
    public void ResumingAndExpandingAgainKeepsTheLiveGroupTurn()
    {
        var handler = (ItemMouseDragHandler)RuntimeHelpers.GetUninitializedObject(typeof(ItemMouseDragHandler));
        var item = DraggedItem(new GridShapeBuilder(3, 1).SetDataFill(1).SetTransform(2, 3, true, 3));
        item.tempShape.SetOrientation(0);
        var single = new DragAmounts.SingleDrag(handler, item);
        Assert.Equal(1, single.Turns);

        // The group turns once more. StartDrag resets tempShape but leaves the graphic alone.
        item.tempShape.Set(item.modifiedShape);
        single.RestoreOrientation(1);
        Assert.Equal(1, item.tempShape.orientation);
        Assert.True(item.tempShape.flipped);
        Assert.Equal(2, new DragAmounts.SingleDrag(handler, item).Turns);
    }

    [Fact]
    public void ResumingSingleDragOnlyWritesWritableGameMembers()
    {
        // Check the actual reflection targets without starting Unity's rendering/input loop.
        using var module = DseCecil.ModuleDefinition.ReadModule(typeof(DragAmounts).Assembly.Location);
        var resume = module.GetType(typeof(DragAmounts).FullName).NestedTypes.Single(t => t.Name == "SingleDrag")
            .Methods.Single(m => m.Name == "Resume");
        string? member = null;
        var writes = new List<string>();
        foreach (var instruction in resume.Body.Instructions)
        {
            if (instruction.OpCode == DseCecil.Cil.OpCodes.Ldstr) member = (string)instruction.Operand;
            if (instruction.Operand is DseCecil.MethodReference { Name: "Set", DeclaringType.Name: "ModReflect" })
                writes.Add(Assert.IsType<string>(member));
        }
        Assert.NotEmpty(writes);
        var handler = (ItemMouseDragHandler)RuntimeHelpers.GetUninitializedObject(typeof(ItemMouseDragHandler));
        foreach (var name in writes)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var field = typeof(ItemMouseDragHandler).GetField(name, flags);
            var property = typeof(ItemMouseDragHandler).GetProperty(name, flags);
            var type = field?.FieldType ?? property?.PropertyType;
            Assert.NotNull(type);
            var value = type.IsValueType ? Activator.CreateInstance(type) : null;
            var error = Record.Exception(() => ModReflect.Set(handler, name, value));
            Assert.True(error == null, $"Resuming a drag cannot write ItemMouseDragHandler.{name}: {error}");
        }
    }

    [Fact]
    public void ExpandsEveryOriginalKindWithoutChangingTheOriginalSelection()
    {
        var bolt = new Item("bolt");
        var nut = new Item("nut");
        var otherBolt = new Item("bolt");
        var otherNut = new Item("nut");
        var wire = new Item("wire");
        Grid(bolt, nut, otherBolt, otherNut, wire);
        var selection = new DragAmounts.SelectionKinds([bolt, nut]);

        Assert.Equal([bolt, nut, otherBolt, otherNut], selection.MatchingItems());
        Assert.Equal(new HashSet<GameItem> { bolt, nut }, selection.Originals);
        Assert.Equal([bolt, nut, otherBolt, otherNut], selection.MatchingItems());
    }

    [Fact]
    public void EachSourceExpandsOnlyItsOriginalKinds()
    {
        var bolt = new Item("bolt");
        var otherBolt = new Item("bolt");
        var unrelatedNut = new Item("nut");
        Grid(bolt, otherBolt, unrelatedNut);
        var nut = new Item("nut");
        var otherNut = new Item("nut");
        var unrelatedBolt = new Item("bolt");
        Grid(nut, otherNut, unrelatedBolt);
        var elsewhere = new Item("bolt");
        Grid(elsewhere);

        var matches = new DragAmounts.SelectionKinds([bolt, nut]).MatchingItems().ToHashSet();
        Assert.Equal(new HashSet<GameItem> { bolt, otherBolt, nut, otherNut }, matches);

        var inventoryItems = new DragAmounts.SelectionKinds([bolt, nut]).MatchingItems(entireInventory: true).ToHashSet();
        Assert.Equal(new HashSet<GameItem> { bolt, otherBolt, unrelatedNut, nut, otherNut, unrelatedBolt }, inventoryItems);
    }

    [Fact]
    public void WholeInventoryExpansionDoesNotRedefineMatchingKindsOrOriginalSelection()
    {
        var original = new Item("bolt");
        var otherBolt = new Item("bolt");
        var nut = new Item("nut");
        Grid(original, otherBolt, nut);
        var selection = new DragAmounts.SelectionKinds([original]);

        Assert.Equal([original, otherBolt], selection.MatchingItems());
        Assert.Equal([original, otherBolt, nut], selection.MatchingItems(entireInventory: true));
        Assert.Equal([original, otherBolt], selection.MatchingItems());
        Assert.Equal(new HashSet<GameItem> { original }, selection.Originals);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExpandingAcrossBagsLeavesContainersOfSelectedItemsInPlace(bool nested)
    {
        var bottle = new Item("bottle");
        var otherBottle = new Item("bottle");
        var outsidePill = new Item("pill");
        var bag = new Item("bag");
        var spareBag = new Item("bag");
        Grid(bottle, otherBottle, outsidePill, bag, spareBag);
        var pill = new Item("pill");
        var otherPill = new Item("pill");
        var insideBottle = new Item("bottle");
        var inside = Grid(pill, otherPill, insideBottle);
        var parent = bag;
        if (nested)
        {
            parent = new Item("bag");
            ModReflect.Set(Grid(parent), "parent", bag);
        }
        ModReflect.Set(inside, "parent", parent);

        var selection = new DragAmounts.SelectionKinds([bottle, pill]);
        Assert.Equal([bottle, otherBottle, pill, otherPill], selection.MatchingItems());
        Assert.Equal([bottle, otherBottle, outsidePill, spareBag, pill, otherPill, insideBottle],
            selection.MatchingItems(entireInventory: true));
        // Alt must also leave the container alone when it matches another selected bag.
        Assert.Equal([spareBag, pill, otherPill], new DragAmounts.SelectionKinds([spareBag, pill]).MatchingItems());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExcludesPinnedLockedAndRetainedItems(bool entireInventory)
    {
        var original = new Item("bolt");
        var same = new Item("bolt");
        var pinned = new Item("bolt");
        pinned.EnableTag(ItemPinHelper.PINNED_TAG);
        var locked = new Item("bolt") { mayInventoryRemoveItemFunc = (_, _) => false };
        var retained = new Item("bolt") { minSlotAmountItemFunc = (_, _, _) => 1 };
        Grid(original, same, pinned, locked, retained);

        Assert.Equal([original, same], new DragAmounts.SelectionKinds([original]).MatchingItems(entireInventory));
    }

    [Fact]
    public void MatchingKindsAndSourcesStayFixedAcrossRepeatedExpansion()
    {
        var original = new Item("bolt");
        var otherBolt = new Item("bolt");
        var wire = new Item("wire");
        Grid(original, otherBolt, wire);
        var selection = new DragAmounts.SelectionKinds([original]);
        Assert.Equal([original, otherBolt], selection.MatchingItems());

        // An item changing kind or moving cannot redefine what the drag expands.
        original.identifier = "wire";
        Grid(original, new Item("wire"), new Item("bolt"));
        Assert.Equal([otherBolt], selection.MatchingItems());
        Assert.Equal([otherBolt, wire], selection.MatchingItems(entireInventory: true));
        Assert.Equal(new HashSet<GameItem> { original }, selection.Originals);
    }

    private sealed class Item : GameItem
    {
        internal Item(string id) : base(id)
        {
            state.EnableTag("IS_OWNED_TAG");
            modifiedState = state.Clone();
            shape = new GridShapeBuilder(1, 1).SetDataFill(1);
            modifiedShape = shape.Clone();
        }
        public override void Validate() { }
        public override void Destroy() { }
    }

    private static GameGridInventory Grid(params Item[] items)
    {
        var grid = (GameGridInventory)RuntimeHelpers.GetUninitializedObject(typeof(GameGridInventory));
        typeof(GameGridInventory).GetField("items", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(grid, items.Cast<GameItem>().ToList());
        typeof(GameGridInventory).GetField("<inventoryShape>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(grid, new GridShapeBuilder(items.Length + 1, 1) { outside = 1 }.SetDataFill(0));
        for (int i = 0; i < items.Length; i++)
        {
            items[i].parentInventory = grid;
            items[i].modifiedShape = new GridShapeBuilder(items[i].shape).SetPosition(i, 0);
        }
        return grid;
    }
}
