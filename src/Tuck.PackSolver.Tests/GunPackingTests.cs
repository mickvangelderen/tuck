using Tuck.Mod.DebugRecording;
using Tuck.Mod.Packing;
using static Tuck.PackSolver.Tests.GameFixtures;

namespace Tuck.PackSolver.Tests;

public class GunPackingTests
{
    [Fact]
    public void SameStockOnTwoGunsRetainsBothOutlinesAndTheGamesInstallRestrictions()
    {
        var left = Slot();
        var right = Slot();
        var decker = Armed("decker_smg", "double_barrel_stock", "scope_compact");
        var shotgun = Armed("double_barrel_shotgun", "double_barrel_stock");
        Assert.True(left.UncheckedAccept(decker));
        Assert.True(right.UncheckedAccept(shotgun));
        // Restore an existing assembly even when the game blocks a new installation.
        Assert.Equal(GunModFit.No, GunModPlacements.GetFit(decker.identifier, "double_barrel_stock"));
        Assert.Equal(GunModFit.Yes, GunModPlacements.GetFit(shotgun.identifier, "double_barrel_stock"));
        var capture = PackCapture.Capture(Grid(12, 3), Slot(), left, right, () => false);
        var recorded = PackJson.Deserialize(PackJson.Serialize(capture.State, new())).State;
        Assert.Null(StateComparison.Difference(capture.State, recorded));
        var view = new StateView(recorded);
        var replay = new GamePackReplay(recorded);
        Assert.Null(StateComparison.Difference(recorded, replay.Snapshot()));
        Assert.Equal(ParentShapeRule.None, recorded.Definitions["scope_compact"].Rules.ParentShape);
        foreach (var (gun, origin, stockWidth) in new[] { (decker, 2, 2), (shotgun, 3, 4) })
        {
            var id = recorded.Items.Single(i => i.Identifier == gun.identifier).Id;
            var effective = view.Effective(id);
            var row = GunModPlacements.Find(gun.identifier, "double_barrel_stock");
            Assert.Equal((-origin, 0, stockWidth, 2), (row.cellsX, row.cellsY, row.cellsW, row.cellsH));
            Assert.Equal((origin, 0, 7 + origin, gun.shape.height),
                (effective.OriginX, effective.OriginY, effective.Shape.Width, effective.Shape.Height));
            Assert.True(StateComparison.SameShape(PackCapture.Shape(gun.modifiedShape), effective.Shape));
        }
    }

    [Theory]
    [InlineData("double_barrel_shotgun", "short_stock", 7, 2, 0)]
    [InlineData("double_barrel_shotgun", "double_barrel_pistol_grip", 8, 3, 1)]
    [InlineData("stinger_smg", "mag_22", 7, 3, 0)]
    [InlineData("stinger_smg", "mag_22_high", 7, 3, 0)]
    [InlineData("stinger_smg", "mag_22_ext", 7, 4, 0)]
    public void PlacementRowsIncludePartsWithAndWithoutAddedCells(string weapon, string attachment, int width, int height, int origin)
    {
        var left = Slot();
        var gun = Armed(weapon, attachment);
        Assert.True(left.UncheckedAccept(gun));
        var state = PackCapture.Capture(Grid(12, 4), Slot(), left, Slot(), () => false).State;
        var id = state.Items.Single(i => i.Identifier == weapon).Id;
        var effective = new StateView(state).Effective(id);
        Assert.Equal((width, height, origin), (effective.Shape.Width, effective.Shape.Height, effective.OriginX));
        Assert.True(StateComparison.SameShape(PackCapture.Shape(gun.modifiedShape), effective.Shape));
        Assert.Null(StateComparison.Difference(state, new GamePackReplay(state).Snapshot()));
    }

    [Fact]
    public void LooseStockInAnUnclassifiedStorageGridDoesNotModifyTheBay()
    {
        var bay = Owned("smuggler_bay", new GridShapeBuilder().SetData("11", 2));
        var inside = Grid(3, 3);
        Contents(bay, inside);
        var stock = Owned("double_barrel_stock", new GridShapeBuilder().SetData("11", 2));
        stock.EnableTag(GunModHelper.WEAPON_MOD_TAG);
        Attachment(stock);
        Assert.True(inside.UncheckedAccept(stock));
        var left = Slot();
        Assert.True(left.UncheckedAccept(bay));
        var state = PackCapture.Capture(Grid(4, 4), Slot(), left, Slot(), () => false).State;
        var owner = state.Items.Single(i => i.Identifier == bay.identifier);
        Assert.Equal(AdmissionKind.Unsupported, state.Inventories.Single(i => i.OwnerItemId == owner.Id).Admission.Kind);
        Assert.Same(owner.Shape, new StateView(state).Effective(owner.Id).Shape);
    }

    [Fact]
    public void GameWrapperDoesNotMakeAnUnknownPartSafe()
    {
        var part = Owned("unrecognized_part", new GridShapeBuilder().SetData("11", 2));
        part.EnableTag(GunModHelper.WEAPON_MOD_TAG);
        part.parentItemShapeModifierForItemFunc = (_, _, _, _, _, _) => throw new Exception("Unknown fallback.");
        GunModHelper.UsePlacementTable(part);
        Assert.Equal(ParentShapeRule.Unsupported, GameRuleCapture.Definition(part).Rules.ParentShape);
    }

    [Theory]
    [InlineData("decker_smg", "double_barrel_stock")]
    [InlineData("double_barrel_shotgun", "double_barrel_stock")]
    [InlineData("decker_smg", "grip_express")]
    [InlineData("smg", "stock")]
    public void ExactFitOverflowAndObstructionMatchTheGameInEveryOrientation(string weapon, string attachment)
    {
        foreach (bool flip in new[] { false, true })
        for (int rotation = 0; rotation < 4; rotation++)
        {
            var gun = Armed(weapon, attachment);
            var left = Slot();
            Assert.True(left.UncheckedAccept(gun));
            var snug = new GridShapeBuilder(gun.modifiedShape).SetTransform(0, 0, flip, rotation);
            var grid = Grid(snug.globalWidth, snug.globalHeight);
            var capture = PackCapture.Capture(grid, Slot(), left, Slot(), () => false);
            var id = capture.State.Items.Single(i => i.Identifier == weapon).Id;
            var part = capture.Bindings.Items.Values.Single(i => i.identifier == attachment);
            var socket = part.parentInventory;
            var simulation = new TransferSimulation(capture.State);
            var item = simulation.Items[id];
            var effective = simulation.View.Effective(id);
            var placement = effective.FromEffective(item.Shape, PackCapture.Transform(snug));
            var plan = new PackPlan(capture.State.StateId, [new(id, new("ground", placement))]);
            Assert.Equal(1, grid.TryInventorySlot(gun, 1, snug).numTransfer);
            Assert.Contains(placement, simulation.Positions(item, simulation.Inventories["ground"]));
            var final = PlanReplay.Replay(capture.State, plan);
            Assert.Null(StateComparison.Difference(final, GamePackReplay.Replay(capture.State, plan)));

            // Shift the stock or grip itself one cell beyond its edge, in the current orientation.
            var (x, y) = attachment == "grip_express" ? snug.shape.ForwardTransform(4, 2) : snug.shape.ForwardTransform(0, 0);
            var (innerX, innerY) = attachment == "grip_express" ? snug.shape.ForwardTransform(4, 1) : snug.shape.ForwardTransform(1, 0);
            var outside = new GridShapeBuilder(snug).SetPosition(x - innerX, y - innerY);
            Assert.Equal(0, grid.TryInventorySlot(gun, 1, outside).numTransfer);
            var overflow = new Placement.Grid(placement.X + outside.minX, placement.Y + outside.minY, rotation, flip);
            Assert.False(simulation.Fits(item, simulation.Inventories["ground"], overflow, whole: true));

            var blocker = Owned("blocker", new GridShapeBuilder(1, 1).SetDataFill(1).SetPosition(x, y));
            Assert.True(grid.UncheckedAccept(blocker));
            Assert.Equal(0, grid.TryInventorySlot(gun, 1, snug).numTransfer);
            var blocked = PackCapture.Capture(grid, Slot(), left, Slot(), () => false).State;
            var blockedId = blocked.Items.Single(i => i.Identifier == weapon).Id;
            var attempt = new PackPlan(blocked.StateId, [new(blockedId, new("ground", placement))]);
            Assert.Throws<InvalidOperationException>(() => PlanReplay.Replay(blocked, attempt));

            Assert.True(grid.Expel(blocker));
            var execution = PackExecutor.Execute(capture, plan);
            Assert.True(execution.Status == ExecutionStatus.Completed, execution.Detail);
            Assert.Equal(PackCapture.Transform(snug), PackCapture.Transform(gun.modifiedShape));
            Assert.Same(socket, part.parentInventory);
        }
    }

    [Theory]
    [SolverData]
    [Trait("Category", "SolverContract")]
    public void PacksALegalDeckerWithItsGripInASnugBag(string solverName)
    {
        var ground = Grid(7, 3);
        var gun = Armed("decker_smg", "grip_express");
        Assert.Equal(GunModFit.Yes, GunModPlacements.GetFit(gun.identifier, "grip_express"));
        Assert.Equal(1, gun.modifiedShape.GetLocal(4, 2));
        Assert.True(ground.UncheckedAccept(gun));
        var pack = Slot();
        var bag = Owned("backpack_small", new GridShapeBuilder().SetData("1", 1));
        bag.EnableTag("BACKPACK_TAG");
        var inside = Grid(3, 7);
        Contents(bag, inside);
        Assert.True(pack.UncheckedAccept(bag));
        var left = Slot();
        var right = Slot();
        left.overrideLockInsert = right.overrideLockInsert = true;
        var capture = PackCapture.Capture(ground, pack, left, right, () => false);
        var result = SolverUnderTest.Solve(solverName, new(capture.State));
        Assert.Equal(PlanningStatus.Improved, result.Status);
        Assert.Equal(ExecutionStatus.Completed, PackExecutor.Execute(capture, result.Plan).Status);
        Assert.Same(inside, gun.parentInventory);
    }

    [Theory]
    [SolverData]
    [Trait("Category", "SolverContract")]
    public void UnknownShapeCallbackKeepsTheAssemblyInPlace(string solverName)
    {
        var ground = Grid(12, 4);
        var gun = Armed("decker_smg", "scope_compact");
        Assert.True(ground.UncheckedAccept(gun));
        var scope = GraphUtils.FindChildrenType<GameItem>(gun).Single();
        scope.parentItemShapeModifierForItemFunc = (_, _, _, _, _, _) => throw new Exception("Do not invoke unknown effects.");
        var state = PackCapture.Capture(ground, Slot(), Slot(), Slot(), () => false).State;
        Assert.Equal(ParentShapeRule.Unsupported, state.Definitions["scope_compact"].Rules.ParentShape);
        var result = SolverUnderTest.Solve(solverName, new(state));
        Assert.Equal(PlanningStatus.Unsupported, result.Status);
        Assert.Empty(result.Plan.Steps);
    }

    private static GameItem Armed(string weapon, params string[] parts)
    {
        // Local cell masks from the 101-Rev5 weapon sprites.
        var body = weapon switch
        {
            "decker_smg" => "111111111111111100000",
            "stinger_smg" => "001111111111111100000",
            "smg" => "111111111111111110000",
            "double_barrel_shotgun" => "11111111111111",
            _ => throw new ArgumentException(weapon)
        };
        var gun = Owned(weapon, new GridShapeBuilder().SetData(body, 7));
        gun.EnableTag(GunHelper.ADV_GUN_TAG);
        var slots = parts.Select(_ => Slot()).ToArray();
        Contents(gun, slots);
        for (int i = 0; i < parts.Length; i++)
        {
            var (width, height) = parts[i] switch
            {
                "double_barrel_stock" => (4, 2),
                "double_barrel_pistol_grip" => (2, 3),
                "stock" => (3, 2),
                "short_stock" or "mag_22" or "mag_22_high" => (1, 2),
                "mag_22_ext" => (1, 3),
                "grip_express" => (2, 2),
                "scope_compact" => (2, 1),
                _ => throw new ArgumentException(parts[i])
            };
            var part = Owned(parts[i], new GridShapeBuilder(width, height).SetDataFill(1));
            part.EnableTag(GunModHelper.WEAPON_MOD_TAG);
            Attachment(part);
            Assert.True(slots[i].UncheckedAccept(part));
        }
        return gun;
    }

    private static GameItem Owned(string identifier, GridShape shape)
    {
        var item = new FixtureItem(identifier, shape) { unitValue = 10 };
        item.EnableTag("IS_OWNED_TAG");
        return item;
    }
}
