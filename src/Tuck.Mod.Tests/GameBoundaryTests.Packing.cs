using global::Tuck.PackSolver;
using global::Tuck.PackSolver.Solvers;
using Tuck.Mod.Packing;

namespace Tuck.Mod.Tests;

public partial class GameBoundaryTests
{
    private static PixelWindow Contents(GameItem owner, GameGridInventory grid)
    {
        var window = Raw<PixelWindow>();
        Field(window, typeof(PixelWindow), "<childElement>k__BackingField", grid);
        Field(owner, typeof(GameItem), "<contentWindow>k__BackingField", window);
        return window;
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
    public void StashBlocksGroundCellsButOnlyLooseLootComesHome()
    {
        var stash = new FixtureItem(HiddenStashHelper.IDENTIFIER, 40);
        var bag = new FixtureItem("fanny_pack", 20);
        Contents(bag, Grid(new FixtureItem("valuables", 500)));
        var storage = Grid(bag);
        HiddenStashHelper.InitStash(stash, Contents(stash, storage), storage);
        stash.ModifyTag(HiddenStashHelper.REPAIR_COUNT_INT, t => t.SetInt(HiddenStashHelper.REPAIR_SCRAP_NEEDED));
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
}
