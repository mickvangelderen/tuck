using System.Reflection;
using System.Runtime.CompilerServices;
using global::Tuck.PackSolver;
using global::Tuck.PackSolver.Solvers;
using Tuck.Mod.Packing;

namespace Tuck.Mod.Tests;

[Collection("Game config")]
public class BackpackReturnTests : IDisposable
{
    private readonly string _id = "tuck-backpack-test-" + Guid.NewGuid().ToString("N");
    private readonly UISettings _previousSettings = UISettings.current;
    private readonly EmporiumEntry _previousEntry = EmporiumEntry.Instance;
    private readonly EmporiumEntry _entry = Raw<EmporiumEntry>();
    private readonly ModConfig _config;
    private static Dictionary<string, ModConfig> Configs =>
        (Dictionary<string, ModConfig>)typeof(ModConfig).GetField("configs", BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null)!;

    public BackpackReturnTests()
    {
        UISettings.current = Raw<UISettings>();
        UISettings.current.gridSize = 16;
        typeof(EmporiumEntry).GetProperty(nameof(EmporiumEntry.Instance))!.SetValue(null, _entry);
        _entry.invElement = Grid();
        Field(_entry, typeof(EmporiumEntry), "<backInvinvElement>k__BackingField", Grid());
        Field(_entry, typeof(EmporiumEntry), "<backInvinvElementCounter>k__BackingField", Grid());
        Field(_entry, typeof(EmporiumEntry), "<showcaseElement>k__BackingField", Grid());
        _entry.afterhourInventory = Grid();
        _entry.afterhourPocketSlotInvBackpack = Raw<Slot>();
        _entry.afterhourPocketSlotInvLeft = Raw<Slot>();
        _entry.afterhourPocketSlotInvRight = Raw<Slot>();
        _config = (ModConfig)Activator.CreateInstance(typeof(ModConfig), BindingFlags.Instance | BindingFlags.NonPublic,
            null, [_id], null)!;
        Configs.Add(_id, _config);
        BackpackReturn.Register(new Options(new ModManifest { ID = _id, Name = "Tuck" }));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    public void RestoresSelectedInstancePositionAndOrientationBeforeHandLoot(int rotation, bool flipped)
    {
        var bag = Bag(3, 2, rotation, flipped);
        var identical = Bag();
        Put(bag, _entry.invElement);
        Put(identical, _entry.invElement);
        LeaveWith(bag);
        Put(new Item("loot"), _entry.afterhourPocketSlotInvLeft);

        Return();

        Assert.Same(_entry.invElement, bag.parentInventory);
        AssertPlacement(bag, 3, 2, rotation, flipped);
        Assert.Same(_entry.invElement, identical.parentInventory);
        AssertPlacement(identical, 0, 0, 0, false);
        Assert.Equal("loot", Assert.Single(_entry.backInvinvElement.childItems).identifier);
        Assert.Null(_entry.afterhourPocketSlotInvBackpack.childItem);
    }

    [Fact]
    public void BlockedSpotFallsBackWithoutMovingTheOccupant()
    {
        var bag = Bag(3, 2, 1, true);
        Put(bag, _entry.invElement);
        LeaveWith(bag);
        var occupant = new Item("loot") { modifiedShape = new GridShapeBuilder(1, 1).SetDataFill(1).SetPosition(3, 2) };
        Put(occupant, _entry.invElement);

        Return();

        Assert.Same(_entry.backInvinvElement, bag.parentInventory);
        Assert.Same(occupant, Assert.Single(_entry.invElement.childItems));
        AssertPlacement(occupant, 3, 2, 0, false);
    }

    [Theory]
    [InlineData("insert")]
    [InlineData("remove")]
    [InlineData("rule")]
    public void RefusedRestorationLeavesTheBagInItsCarriedSlot(string restriction)
    {
        var bag = Bag();
        Put(bag, _entry.invElement);
        LeaveWith(bag);
        if (restriction == "insert") _entry.invElement.overrideLockInsert = true;
        if (restriction == "remove") _entry.afterhourPocketSlotInvBackpack.overrideLockRemove = true;
        if (restriction == "rule") _entry.invElement.mayInventoryAddItemFunc = (_, _) => false;

        BackpackReturn.BeforeReturn(_entry);

        Assert.Same(bag, _entry.afterhourPocketSlotInvBackpack.childItem);
        Assert.Empty(_entry.invElement.childItems);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DoesNotSubstituteAnIdenticalBagOrRetrieveOneLeftBehind(bool bringOriginalInHand)
    {
        var original = Bag(3, 2, 1, true);
        var replacement = Bag();
        Put(original, _entry.invElement);
        LeaveWith(original);
        Put(original, bringOriginalInHand ? _entry.afterhourPocketSlotInvLeft : _entry.afterhourInventory);
        Put(replacement, _entry.afterhourPocketSlotInvBackpack);

        Return();

        Assert.Same(_entry.backInvinvElement, replacement.parentInventory);
        if (bringOriginalInHand)
        {
            Assert.Same(_entry.invElement, original.parentInventory);
            AssertPlacement(original, 3, 2, 1, true);
        }
        else
        {
            Assert.Null(original.parentInventory); // Vanilla discards the ground contents.
            Assert.Empty(_entry.invElement.childItems);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RestoresIntoOriginalContainerOnlyWhileItRemainsInTheShop(bool containerRemoved)
    {
        var bag = Bag(3, 2, 1, true);
        var container = new Item("container");
        var contents = Grid();
        contents.AddParent(container);
        Put(container, _entry.invElement);
        Put(bag, contents);
        LeaveWith(bag);
        if (containerRemoved) _entry.invElement.Expel(container);

        Return();

        Assert.Same(containerRemoved ? _entry.backInvinvElement : contents, bag.parentInventory);
        if (!containerRemoved) AssertPlacement(bag, 3, 2, 1, true);
    }

    private GridInventory EquipBackpack()
    {
        var bag = new Item("backpack_small");
        var contents = Grid();
        var window = Raw<PixelWindow>();
        Field(window, typeof(PixelWindow), "<childElement>k__BackingField", contents);
        Field(bag, typeof(GameItem), "<contentWindow>k__BackingField", window);
        ContainerHelper.InitBackpackItem(contents, bag);
        Put(bag, _entry.afterhourPocketSlotInvBackpack);
        return contents;
    }

    [Fact]
    public void PackCollectsJacksonPurchasesFromBothCountersAfterPaging()
    {
        var front = Grid();
        Field(_entry, typeof(EmporiumEntry), "<frontInvinvElement>k__BackingField", front);
        var back = _entry.backInvinvElement;
        var contents = EquipBackpack();

        // Use the game's selection for ShowPageByOffset without the Unity drag and UI handlers.
        var sellers = typeof(StockPageHelper).GetMethod("SellerItemsOnCounters", BindingFlags.NonPublic | BindingFlags.Static)!
            .CreateDelegate<Func<List<GameItem>>>();
        GameGridInventory StowPage()
        {
            var page = Grid();
            foreach (var item in sellers()) GraphUtils.TryAcceptAll(page, item);
            return page;
        }
        Item Show(string id)
        {
            var item = new Item(id) { unitValue = 30 };
            GeneralHelper.SetItemOwned(item, false);
            GraphUtils.TryAcceptAll(front, item);
            return item;
        }

        var first = Show("medicine");
        var firstStock = Show("pills");
        GeneralHelper.SetItemOwned(first);
        var firstPage = StowPage();
        var second = Show("injector");
        var secondStock = Show("water");
        GraphUtils.TryAcceptAll(back, second);
        GeneralHelper.SetItemOwned(second);
        var secondPage = StowPage();
        var currentStock = Show("bandage");
        Assert.Same(front, first.parentInventory);
        Assert.Same(back, second.parentInventory);

        var capture = PackCapture.Capture(_entry.afterhourInventory, _entry.afterhourPocketSlotInvBackpack,
            _entry.afterhourPocketSlotInvLeft, _entry.afterhourPocketSlotInvRight, () => false,
            new Dictionary<string, GameInventory> { ["counter-front"] = front, ["counter-back"] = back });
        var plan = new ContainerFirstPackSolver().Solve(new(capture.State)).Plan;
        Assert.Equal(2, plan.Steps.Count);
        Assert.Equal(ExecutionStatus.Completed, PackExecutor.Execute(capture, plan).Status);
        Assert.Equal(2, contents.childItems.Count);
        Assert.Contains(first, contents.childItems);
        Assert.Contains(second, contents.childItems);
        Assert.Empty(back.childItems);
        Assert.Same(currentStock, Assert.Single(front.childItems));
        Assert.Same(firstStock, Assert.Single(firstPage.childItems));
        Assert.Same(secondStock, Assert.Single(secondPage.childItems));
    }

    private static MachineryPanelRow MachineryContents(GameItem owner, params GameGridInventory[] grids)
    {
        var row = Raw<MachineryPanelRow>();
        var panels = grids.Select(grid =>
        {
            var panel = Raw<MachineryPanel>();
            Field(panel, typeof(MachineryPanel), "<content>k__BackingField", grid);
            return panel;
        }).ToList();
        Field(row, typeof(MachineryPanelRow), "panels", panels);
        var window = Raw<PixelWindow>();
        Field(window, typeof(PixelWindow), "<childElement>k__BackingField", row);
        Field(owner, typeof(GameItem), "<contentWindow>k__BackingField", window);
        return row;
    }

    [Fact]
    public void PackMovesRuinedHullWithoutOpeningOrRearrangingItsPuzzle()
    {
        var bag = EquipBackpack();
        var hull = new Item("ruined_machine_small") { unitValue = RuinedMachineHelper.GetMachinePrice(0) };
        hull.EnableTag("CONTAINER_TAG");
        hull.EnableTag("NESTABLE_DEVICE_TAG");
        hull.EnableTag(RuinedMachineHelper.RUINED_MACHINE_V2_TAG);
        hull.EnableTag(RuinedMachineHelper.RUINED_MACHINE_POPULATED_TAG);
        var outside = Grid();
        var inside = Grid();
        var cache = Grid();
        outside.identifier = RuinedMachineHelper.EXTERNAL_GRID_ID;
        inside.identifier = RuinedMachineHelper.INTERNAL_GRID_ID;
        cache.identifier = RuinedMachineHelper.CACHE_GRID_ID;
        RuinedMachineHelper.SetupPuzzleGrid(outside);
        RuinedMachineHelper.SetupPuzzleGrid(inside);
        var row = MachineryContents(hull, outside, inside, cache);
        var cachePanel = row.GetPanel(RuinedMachineHelper.CACHE_COLUMN);
        Field(cachePanel, typeof(MachineryPanel), "<isHidden>k__BackingField", true);
        hull.contentWindow.openCallback = () => throw new Exception("Packing must not open a salvage puzzle.");

        var swiper = new Item("rm_card_swiper");
        RuinedMachineHelper.InitCardSwiper(swiper, "LOCK_ID_ENG");
        var device = new Item("rm_anti_tamper_powered");
        RuinedMachineHelper.InitAntiTamper(device);
        var battery = new Item("energy_credit");
        battery.EnableTag("power_source_item");
        battery.ModifyTag("power_source_item_energy", t => t.Enable().SetInt(24));
        device.modifiedShape = new GridShapeBuilder(device.shape).SetPosition(1, 0);
        battery.modifiedShape = new GridShapeBuilder(battery.shape).SetPosition(2, 0);
        Put(swiper, outside);
        Put(device, outside);
        Put(battery, outside);
        Assert.True(RuinedMachineHelper.IsAntiTamperArmed(device));
        Put(hull, _entry.afterhourInventory);
        var loot = new Item("wire") { unitValue = 16 };
        GraphUtils.TryAcceptAll(_entry.afterhourInventory, loot);

        var capture = PackCapture.Capture(_entry.afterhourInventory, _entry.afterhourPocketSlotInvBackpack,
            _entry.afterhourPocketSlotInvLeft, _entry.afterhourPocketSlotInvRight, () => false);
        var lootId = capture.State.Items.Single(i => i.Identifier == loot.identifier).Id;
        foreach (var grid in new[] { outside, inside, cache })
        {
            var gridId = capture.Bindings.Inventories.Single(i => i.Value == grid).Key;
            Assert.Throws<InvalidOperationException>(() => PlanReplay.Replay(capture.State,
                new(capture.State.StateId, [new(lootId, new(gridId, new Placement.Grid(3, 0)))])));
        }
        var plan = new ContainerFirstPackSolver().Solve(new(capture.State)).Plan;
        Assert.Equal(2, plan.Steps.Count);
        Assert.All(plan.Steps, step => Assert.Same(bag, capture.Bindings.Inventories[step.Destination.InventoryId]));
        Assert.Equal(ExecutionStatus.Completed, PackExecutor.Execute(capture, plan).Status);
        Assert.Contains(hull, bag.childItems);
        Assert.Contains(loot, bag.childItems);
        Assert.Equal([swiper, device, battery], outside.childItems);
        AssertPlacement(swiper, 0, 0, 0, false);
        AssertPlacement(device, 1, 0, 0, false);
        AssertPlacement(battery, 2, 0, 0, false);
        Assert.True(RuinedMachineHelper.IsLockedSwiper(swiper));
        Assert.True(RuinedMachineHelper.IsAntiTamperArmed(device));
        Assert.Empty(inside.childItems);
        Assert.Empty(cache.childItems);
        Assert.True(cachePanel.isHidden);
        Assert.False(hull.IsTag(RuinedMachineHelper.RUINED_CACHE_REVEALED_TAG));
        Assert.False(hull.IsTag(RuinedMachineHelper.RUINED_MACHINE_TAMPERED_TAG));
    }

    [Fact]
    public void PackCountsRemainingUsesAndCompactedMaterialsOnceAloneAndTogether()
    {
        var powder = new Item("gun_powder");
        AmmoPressHelper.InitComponent(powder, "powder", 90, uses: 60);
        UseCountHelper.Use(powder, 36);
        AmmoPressHelper.RefreshComponentValue(powder);
        Assert.Equal(36, powder.GetValue());

        var wire = MaterialCompactorHelper.KindOfMaterial("wire");
        var tool = new Item(wire.toolId) { unitValue = MaterialCompactorHelper.TOOL_VALUE };
        tool.EnableTag(MaterialCompactorHelper.TOOL_TAG);
        var storage = Grid(6, 3);
        MachineryContents(tool, storage);
        var spool = new Item(wire.compactedId) { unitValue = wire.materialValue };
        spool.EnableTag(MaterialCompactorHelper.COMPACTED_TAG);
        spool.ModifyTag(MaterialCompactorHelper.COMPACTED_COUNT_INT, t => t.Enable().SetInt(1));
        spool.shape = new GridShapeBuilder(3, 3).SetDataFill(1);
        spool.modifiedShape = spool.shape.Clone();
        Put(spool, storage);
        Assert.True(MaterialCompactorHelper.TryPackUnit(tool, wire, wire.materialValue));
        Assert.Equal(32, spool.GetValue());

        CapturedPack Capture() => PackCapture.Capture(_entry.afterhourInventory, _entry.afterhourPocketSlotInvBackpack,
            _entry.afterhourPocketSlotInvLeft, _entry.afterhourPocketSlotInvRight, () => false);
        foreach (var item in new[] { spool, powder })
        {
            Put(item, _entry.afterhourPocketSlotInvRight);
            Assert.Equal(item.GetValue(), PlanReplay.ReturnedValue(Capture().State));
            GraphUtils.TryAcceptAll(_entry.afterhourInventory, item);
        }

        Put(tool, _entry.afterhourPocketSlotInvLeft);
        var capture = Capture();
        var result = new ContainerFirstPackSolver().Solve(new(capture.State));
        Assert.Equal(tool.GetValue(), result.InitialValue);
        Assert.Equal(tool.GetValue() + spool.GetValue() + powder.GetValue(), result.FinalValue);
        Assert.Equal(ExecutionStatus.Completed, PackExecutor.Execute(capture, result.Plan).Status);
        Assert.Same(spool, Assert.Single(storage.childItems));
        Assert.Same(powder, _entry.afterhourPocketSlotInvRight.childItem);
        Assert.Equal(2, MaterialCompactorHelper.GetCount(spool));
        Assert.Equal(24, AmmoPressHelper.GetUsesLeft(powder));
        Assert.Equal(result.FinalValue, PlanReplay.ReturnedValue(Capture().State));
    }

    [Fact]
    public void JacksonRestoresBagAfterShopContentsAndBeforePurchases()
    {
        var bag = Bag(0, 0, 1, true);
        Put(bag, _entry.backInvinvElement);
        var existing = new Item("existing") { modifiedShape = new GridShapeBuilder(1, 1).SetDataFill(1).SetPosition(5, 4) };
        Put(existing, _entry.backInvinvElement);
        LeaveWith(bag);
        var map = Raw<MapUIManager>();
        map.TransferBackInvToCounter();

        map.TransferCounterToBackInv();
        BackpackReturn.AfterCounterRestored();
        var purchase = new Item("purchase");
        GraphUtils.TryAcceptAll(_entry.backInvinvElement, purchase);
        Return();

        Assert.Same(_entry.backInvinvElement, bag.parentInventory);
        AssertPlacement(bag, 0, 0, 1, true);
        AssertPlacement(existing, 5, 4, 0, false);
        Assert.Same(_entry.backInvinvElement, purchase.parentInventory);
        Assert.False(bag.modifiedShape.Intersects(purchase.modifiedShape));
        Assert.Equal(3, _entry.backInvinvElement.childItems.Count);
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("unregistered")]
    [InlineData("loaded")]
    [InlineData("no bag")]
    public void ClearsMemoryWhenTheTripIsNoLongerApplicable(string reason)
    {
        var bag = Bag(3, 2, 1, true);
        Put(bag, _entry.invElement);
        LeaveWith(bag);
        switch (reason)
        {
            case "disabled": SetEnabled(false); SetEnabled(true); break;
            case "unregistered": BackpackReturn.Unregister(); break;
            case "loaded":
                typeof(ModHook).GetMethod("FireOnGameLoadedInit", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null);
                break;
            case "no bag": BackpackReturn.Remember(_entry); break;
        }

        Return();

        Assert.Same(_entry.backInvinvElement, bag.parentInventory);
    }

    private void LeaveWith(GameItem bag)
    {
        _entry.selectedBackpack = bag;
        BackpackReturn.Remember(_entry);
        _entry.TransferBackpackToInv();
        Assert.Same(bag, _entry.afterhourPocketSlotInvBackpack.childItem);
    }

    private void Return()
    {
        BackpackReturn.BeforeReturn(_entry);
        _entry.TransferAfterhourToInv();
    }

    private void SetEnabled(bool enabled)
    {
        var setting = (ConfigEntry<bool>)_config.Get("return_backpack");
        var property = typeof(ConfigEntry).GetProperty(nameof(ConfigEntry.Config))!;
        property.SetValue(setting, null);
        try { setting.Set(enabled); }
        finally { property.SetValue(setting, _config); }
    }

    private static Item Bag(int x = 0, int y = 0, int rotation = 0, bool flipped = false) =>
        new("large_backpack") { modifiedShape = new GridShapeBuilder(2, 1).SetDataFill(1).SetTransform(x, y, flipped, rotation) };

    private static void AssertPlacement(GameItem item, int x, int y, int rotation, bool flipped) =>
        Assert.Equal((x, y, rotation, flipped),
            (item.modifiedShape.minX, item.modifiedShape.minY, item.modifiedShape.orientation, item.modifiedShape.flipped));

    private static void Put(GameItem item, GameInventory inventory)
    {
        item.parentInventory?.Expel(item);
        Assert.True(inventory.UncheckedAccept(item));
    }

    private static T Raw<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    private static void Field(object obj, Type type, string name, object? value) =>
        type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(obj, value);

    private static GridInventory Grid(int width = 8, int height = 6)
    {
        var grid = Raw<GridInventory>();
        Field(grid, typeof(GameGridInventory), "items", new List<GameItem>());
        Field(grid, typeof(GameGridInventory), "<inventoryShape>k__BackingField",
            new GridShapeBuilder(width, height) { outside = 1 }.SetDataFill(0));
        return grid;
    }

    // Keep the game's placement validation and SlotMarker transfers; omit rendering and UI notifications.
    private sealed class GridInventory : GameGridInventory
    {
        private GridInventory() : base(1, 1) { }
        public override void Validate() { }
        private List<GameItem> Items => (List<GameItem>)typeof(GameGridInventory)
            .GetField("items", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(this)!;
        public override bool UncheckedAccept(GameItem item)
        {
            if (item.parentInventory != null) return false;
            Items.Add(item);
            item.parentInventory = this;
            return true;
        }
        public override bool Expel(GameItem item)
        {
            if (item.parentInventory != this || !Items.Remove(item)) return false;
            item.parentInventory = null;
            return true;
        }
    }

    private sealed class Slot : GameSlotInventory
    {
        public override bool UncheckedAccept(GameItem item)
        {
            if (item.parentInventory != null || childItem != null) return false;
            Field(this, typeof(GameSlotInventory), "currentItem", item);
            item.parentInventory = this;
            return true;
        }
        public override bool Expel(GameItem item)
        {
            if (item.parentInventory != this || childItem != item) return false;
            Field(this, typeof(GameSlotInventory), "currentItem", null);
            item.parentInventory = null;
            return true;
        }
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
        public override void Destroy() => throw new InvalidOperationException("Returning must not destroy items.");
    }

    public void Dispose()
    {
        BackpackReturn.Unregister();
        Configs.Remove(_id);
        UISettings.current = _previousSettings;
        typeof(EmporiumEntry).GetProperty(nameof(EmporiumEntry.Instance))!.SetValue(null, _previousEntry);
    }
}
