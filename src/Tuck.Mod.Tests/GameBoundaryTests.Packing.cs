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
}
