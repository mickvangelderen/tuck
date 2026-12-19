using global::Tuck.PackSolver;
using global::Tuck.PackSolver.Solvers;
using Tuck.Mod.Packing;

namespace Tuck.Mod.Tests;

public partial class GameBoundaryTests
{
    private static PixelWindow Contents(GameItem owner, PixelElement content)
    {
        var window = Raw<PixelWindow>();
        Field(window, typeof(PixelWindow), "<childElement>k__BackingField", content);
        Field(owner, typeof(GameItem), "<contentWindow>k__BackingField", window);
        return window;
    }

    private static FixtureItem MaterialTool(string id, params GameItem[] items)
    {
        var tool = new FixtureItem(id, MaterialCompactorHelper.TOOL_VALUE);
        tool.SetGameItemType("TOOL");
        tool.EnableTag(MaterialCompactorHelper.TOOL_TAG);
        var grid = Grid(6, 3, items);
        var panel = Raw<MachineryPanel>();
        Field(panel, typeof(MachineryPanel), "<content>k__BackingField", grid);
        var row = Raw<MachineryPanelRow>();
        Field(row, typeof(MachineryPanelRow), "panels", new List<MachineryPanel> { panel });
        Contents(tool, row);
        return tool;
    }

    private static PackState Pack(PackState state)
    {
        var result = new ContainerFirstPackSolver().Solve(new PackProblem(state));
        return PlanReplay.Replay(state, result.Plan);
    }

    private static GameSlotInventory LockedSlot(GameItem? item = null)
    {
        var slot = Raw<GameSlotInventory>();
        if (item != null)
        {
            Field(slot, typeof(GameSlotInventory), "currentItem", item);
            item.parentInventory = slot;
        }
        slot.overrideLockInsert = slot.overrideLockRemove = true;
        return slot;
    }

    [Fact]
    [Trait("Category", "PackingPolicy")]
    public void ExecutorRejectsUsingAToolboxSlotAsTemporaryStorageBeforeMovingAnything()
    {
        var box = new FixtureItem("toolbox");
        var slot = Raw<GameSlotInventory>();
        slot.identifier = "toolbox_slot_0";
        Contents(box, slot);
        var tool = new FixtureItem("screwdriver");
        tool.SetGameItemType("TOOL");
        var ground = Grid(tool);
        var capture = PackCapture.Capture(ground, LockedSlot(), LockedSlot(box), Raw<GameSlotInventory>(), () => false);
        var state = capture.State;
        var inventory = Assert.Single(state.Inventories, i => i.Admission.Kind == AdmissionKind.Toolbox);
        var id = state.Items.Single(i => i.Identifier == tool.identifier).Id;
        var fill = new TransferStep(id, new(inventory.Id, new Placement.Slot()));
        var remove = new TransferStep(id, new(state.Roots.Right, new Placement.Slot()));

        var error = Assert.Throws<InvalidOperationException>(() =>
            PackExecutor.Execute(capture, new(state.StateId, [fill, remove])));
        Assert.Contains("Step 1", error.Message);
        Assert.Same(ground, tool.parentInventory);
    }

    [Fact]
    public void StashBlocksGroundCellsButOnlyLooseLootComesHome()
    {
        var stash = new FixtureItem(HiddenStashHelper.IDENTIFIER, 40);
        var organizer = MaterialTool("parts_organizer", new FixtureItem("common_electronic", 33));
        var storage = Grid(organizer);
        ContainerHelper.InitSmugglerBay(storage, stash);
        HiddenStashHelper.InitStash(stash, Contents(stash, storage), storage);
        stash.ModifyTag(HiddenStashHelper.REPAIR_COUNT_INT, t => t.SetInt(HiddenStashHelper.REPAIR_SCRAP_NEEDED));
        Assert.True(storage.mayInventoryAddItemFunc(organizer, storage));
        var loot = new FixtureItem("loot", 20);
        loot.modifiedShape = new GridShapeBuilder(loot.shape).SetPosition(1, 0);
        var state = Capture(Grid(stash, loot)).State;

        var fixedStash = state.Items.Single(i => i.Identifier == stash.identifier);
        var loose = state.Items.Single(i => i.Identifier == loot.identifier);
        Assert.Throws<InvalidOperationException>(() => PlanReplay.Replay(state,
            new(state.StateId, [new(loose.Id, fixedStash.Location)])));

        var packed = Pack(state);
        Assert.Equal(fixedStash.Location, packed.Items.Single(i => i.Id == fixedStash.Id).Location);
        Assert.True(PlanReplay.IsReturned(packed, loose.Id));
        Assert.Equal(20, PlanReplay.ReturnedValue(packed));
    }

    [Theory]
    [InlineData(HopperHelper.INTAKE_ID, HopperHelper.INTAKE_TAG)]
    [InlineData(HopperHelper.OUTLET_ID, HopperHelper.OUTLET_TAG)]
    public void GunsmithBayMatchesManualHopperPlacement(string id, string tag)
    {
        Check();
        Check(hopperOwned: false);
        Check(bayOwned: false);
        Check(excludeHoppers: true);

        void Check(bool hopperOwned = true, bool bayOwned = true, bool excludeHoppers = false)
        {
            var hopper = new FixtureItem(id, HopperHelper.VALUE);
            hopper.EnableTag(tag);
            GeneralHelper.SetItemOwned(hopper, hopperOwned);
            var bay = new FixtureItem("storage_bay_gun", 400);
            GeneralHelper.SetItemOwned(bay, bayOwned);
            var grid = Grid();
            Contents(bay, grid);
            grid.AddParent(bay);
            if (excludeHoppers) grid.EnableTag(HopperHelper.NO_HOPPER_INVENTORY_TAG);
            // The grid checks the hopper exception before the bay's own admission callback.
            grid.mayInventoryAddItemFunc = (_, _) => false;
            bool manual = grid.MayHaveValidInventorySlot(hopper);
            Assert.Equal(hopperOwned && bayOwned && !excludeHoppers, manual);

            var state = PackCapture.Capture(Grid(hopper), LockedSlot(), LockedSlot(bay), LockedSlot(), () => false).State;
            var packed = Pack(state);
            var item = packed.Items.Single(i => i.Identifier == id);
            Assert.Equal(manual, PlanReplay.IsReturned(packed, item.Id));
        }
    }

    [Theory]
    [InlineData("handmade_pistol_frame", "GUN_FRAME_TAG", true)]
    [InlineData("stinger_smg_frame", "GUN_FRAME_TAG", true)]
    [InlineData("decker_smg_frame", "GUN_FRAME_TAG", true)]
    [InlineData("primer", "SECURITY_SUPPLY", true)]
    [InlineData("used_casing_10", "RELOAD_COMPONENT_TAG", true)]
    [InlineData("precision_tool", "PRECISION_TOOL_TAG", true)]
    [InlineData("filament_spool", null, true)]
    [InlineData("scrap_metal", null, false)]
    public void GunsmithBayAsOnlySpaceAcceptsFramesAndSupplies(string id, string? tag, bool allowed)
    {
        var bay = new FixtureItem("storage_bay_gun", 400);
        Contents(bay, Grid());
        var loot = new FixtureItem(id, 30);
        if (tag != null) loot.EnableTag(tag);
        var state = PackCapture.Capture(Grid(loot), LockedSlot(), LockedSlot(bay), LockedSlot(), () => false).State;

        var packed = Pack(state);
        var storage = packed.Inventories.Single(i => i.OwnerItemId != null);
        var item = packed.Items.Single(i => i.Identifier == id);
        Assert.Equal(allowed ? storage.Id : packed.Roots.Ground, item.Location.InventoryId);
        Assert.Equal(allowed ? 430 : 400, PlanReplay.ReturnedValue(packed));
    }

    [Theory]
    [InlineData("scrap_metal")]
    [InlineData("junk")]
    [InlineData("common_electronic")]
    [InlineData("nuts_metal")]
    [InlineData("wire")]
    [InlineData("printer_plastic")]
    public void OnlyTheMatchingToolCarriesLooseAndCompactedMaterial(string material)
    {
        var kind = MaterialCompactorHelper.KindOfMaterial(material);
        foreach (var id in MaterialCompactorHelper.TOOL_IDS)
        {
            var tool = MaterialTool(id);
            var package = new FixtureItem(kind.compactedId, kind.materialValue * 7);
            package.EnableTag(MaterialCompactorHelper.COMPACTED_TAG);
            package.ModifyTag(MaterialCompactorHelper.COMPACTED_COUNT_INT, t => t.Enable().SetInt(7));
            package.shape = new GridShapeBuilder(3, 3).SetDataFill(1);
            package.modifiedShape = package.shape.Clone();
            var loose = new FixtureItem(material, kind.materialValue);
            loose.modifiedShape = new GridShapeBuilder(loose.shape).SetPosition(3, 0);
            var ground = Grid(4, 3, package, loose);
            var state = PackCapture.Capture(ground, LockedSlot(), LockedSlot(tool), LockedSlot(), () => false).State;

            var packed = Pack(state);
            var storage = packed.Inventories.Single(i => i.OwnerItemId != null);
            var destination = id == kind.toolId ? storage.Id : packed.Roots.Ground;
            Assert.Equal(destination, packed.Items.Single(i => i.Identifier == material).Location.InventoryId);
            Assert.Equal(destination, packed.Items.Single(i => i.Identifier == package.identifier).Location.InventoryId);
            Assert.Equal(tool.GetValue() + (id == kind.toolId ? kind.materialValue * 8 : 0), PlanReplay.ReturnedValue(packed));
        }
    }

    [Fact]
    public void AToolLeftOnTheGroundAddsNoCarryingSpace()
    {
        var tool = MaterialTool("wire_spooler");
        var wire = new FixtureItem("wire", 16);
        wire.modifiedShape = new GridShapeBuilder(wire.shape).SetPosition(1, 0);
        var state = PackCapture.Capture(Grid(tool, wire), LockedSlot(), LockedSlot(), LockedSlot(), () => false).State;

        var packed = Pack(state);
        Assert.All(packed.Items, item => Assert.Equal(packed.Roots.Ground, item.Location.InventoryId));
        Assert.Equal(0, PlanReplay.ReturnedValue(packed));
    }
}
