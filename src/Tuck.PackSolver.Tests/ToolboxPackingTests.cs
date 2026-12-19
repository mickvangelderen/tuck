using global::Tuck.PackSolver;
using static Tuck.PackSolver.Tests.PackSolverTests;

namespace Tuck.PackSolver.Tests;

[Trait("Category", "PackingPolicy")]
public class ToolboxPackingTests
{
    [Theory]
    [SolverData(true)]
    [SolverData(false)]
    [Trait("Category", "SolverContract")]
    public void OnlyFillsEmptySlotsEvenWhenReplacingAToolWouldPayMore(string solverName, bool full)
    {
        var state = BackpackWithToolbox(full, Item("pipe", "ground", 100, types: ["MELEE_WEAPON"]),
            Item("pin-left", "left", 1, tags: ["PINNED_TAG"]));
        var result = SolverUnderTest.Solve(solverName, new(state));
        var final = GamePackReplay.Replay(state, result.Plan);
        Assert.Equal(full ? "ground" : "slot-4", final.Items.Single(i => i.Id == "pipe").Location.InventoryId);
        AssertSameHotkeys(state, final);
    }

    [Theory]
    [SolverData]
    [Trait("Category", "SolverContract")]
    public void MovesAFullToolboxIntoAPocketWithoutReorderingItsTools(string solverName)
    {
        var state = BackpackWithToolbox(true, Item("loot", "ground", 30), Item("extra", "ground", 20, 1));
        var result = SolverUnderTest.Solve(solverName, new(state));
        var final = GamePackReplay.Replay(state, result.Plan);
        Assert.Equal("left", final.Items.Single(i => i.Id == "box").Location.InventoryId);
        Assert.Equal(result.InitialValue + 50, result.FinalValue);
        AssertSameHotkeys(state, final);
    }

    private static void AssertSameHotkeys(PackState initial, PackState final)
    {
        foreach (var tool in initial.Items.Where(i => i.Identifier == "screwdriver"))
            Assert.Equal(tool.Location, final.Items.Single(i => i.Id == tool.Id).Location);
    }

    private static PackState BackpackWithToolbox(bool full, params ItemState[] extra) => State([
        Item("bag", "back", 5, tags: ["BACKPACK_TAG", "CONTAINER_TAG"]),
        Item("box", "bag-grid", 210, tags: ["CONTAINER_TAG", "NESTABLE_DEVICE_TAG"],
            shape: ShapeState.Rectangle(2, 1), unlocked: 9),
        .. Enumerable.Range(0, 9).Where(i => full || i != 4).Select(i => new ItemState($"tool-{i}", "screwdriver",
            new($"slot-{i}", new Placement.Slot()), 1, i + 1, ShapeState.Rectangle(1, 1), Facts(types: ["TOOL"]))),
        Item("pin-right", "right", 1, tags: ["PINNED_TAG"]),
        .. extra
    ], [
        .. Inventories(),
        new("bag-grid", new InventoryLayout.Grid(ShapeState.Rectangle(2, 1, 0, 1)), new(AdmissionKind.Container), "bag"),
        .. Enumerable.Range(0, 9).Select(i => new InventoryState($"slot-{i}", new InventoryLayout.Slot(),
            new(AdmissionKind.Toolbox, slotIndex: i), "box"))
    ]);
}
