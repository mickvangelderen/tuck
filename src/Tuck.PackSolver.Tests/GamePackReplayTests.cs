using Newtonsoft.Json.Linq;
using Tuck.Mod.DebugRecording;
using Tuck.Mod.Packing;
using static Tuck.PackSolver.Tests.PackSolverTests;
using Xunit.Sdk;

namespace Tuck.PackSolver.Tests;

public class GamePackReplayTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CannotCarryAParentWhoseChildHasUnknownEffects(bool stateModifier)
    {
        var state = State([Item("bag", "ground", 1), Item("child", "inside", 10)],
            Inventories().Append(new InventoryState("inside", new InventoryLayout.Grid(ShapeState.Rectangle(1, 1, 0, 1)),
                new(AdmissionKind.Owned), "bag")).ToArray(),
            new ItemDefinition("child", rules: new(parentShape: stateModifier ? ParentShapeRule.None : ParentShapeRule.Unsupported,
                unsupportedParentState: stateModifier)));
        var game = new GamePackReplay(state);

        Assert.Throws<NotSupportedException>(() => game.Execute(new(state.StateId, [Place("bag", "left")])));

        Assert.Same(game.Inventories["ground"], game.Items["bag"].parentInventory);
        Assert.Same(game.Inventories["inside"], game.Items["child"].parentInventory);
    }

    [Fact]
    public void CannotCarryAParentWhoseInventoryHasUnknownEffects()
    {
        var state = State([Item("bag", "ground", 1)],
            Inventories().Append(new InventoryState("inside", new InventoryLayout.Grid(ShapeState.Rectangle(1, 1, 0, 1)),
                new(AdmissionKind.Container), "bag", unsupportedParentEffects: true)).ToArray());
        var game = new GamePackReplay(state);

        Assert.Throws<NotSupportedException>(() => game.Execute(new(state.StateId, [Place("bag", "left")])));

        Assert.Same(game.Inventories["ground"], game.Items["bag"].parentInventory);
    }

    [Theory]
    [InlineData("silencer", "smg")]
    [InlineData("silencer2", "smg")]
    [InlineData("silencer_makeshift", "smg")]
    [InlineData("barrel", "smg")]
    [InlineData("compensator", "smg")]
    [InlineData("bipod", "smg")]
    [InlineData("gl", "smg")]
    [InlineData("grip", "smg")]
    [InlineData("mag_10mm_ext", "heavy_handmade_pistol")]
    [InlineData("mag_10mm_smg", "smg")]
    [InlineData("mag_10mm_smg_high", "smg")]
    [InlineData("mag_10mm_smg_box", "smg")]
    [InlineData("mag_22_ext", "printed_gun")]
    [InlineData("stock", "smg")]
    [InlineData("short_stock", "smg")]
    public void LegacyRecordingMatchesGameFactoryShapeAfterTransfer(string attachment, string weapon)
    {
        var state = State([
            Item("gun", "left", 50, identifier: weapon, shape: ShapeState.Rectangle(7, 2)),
            new ItemState("part", attachment, new("mods", new Placement.Slot()), 1, 10, ShapeState.Rectangle(2, 2), Facts())
        ], Inventories().Append(new InventoryState("mods", new InventoryLayout.Slot(), new(AdmissionKind.Owned), "gun")).ToArray(),
            new ItemDefinition(attachment, rules: new(parentShape: ParentShapeRule.GunAttachment)));
        var source = new GamePackReplay(state).Items["gun"];
        var observation = new ItemObservation("gun", PackCapture.Shape(source.modifiedShape), new(),
            source.modifiedXOrigin, source.modifiedYOrigin, Facts(), null);
        var legacy = JObject.Parse(PackJson.Serialize(state, new(), new("test", [Place("gun", "right")]), observations: [observation]));
        Assert.Throws<UnsupportedRuleException>(() => PackJson.Deserialize(legacy.ToString()));
        legacy["rulesVersion"] = 6;
        foreach (JObject item in legacy["state"]!["items"]!) item.Remove("assembled");
        var recording = PackJson.Deserialize(legacy.ToString());
        legacy["observations"] = new JArray();
        Assert.Throws<UnsupportedRuleException>(() => PackJson.Deserialize(legacy.ToString()));
        var game = new GamePackReplay(recording.State);
        game.Execute(recording.Plan!);
        var gun = game.Items["gun"];
        var expected = new StateView(recording.State).Effective("gun");
        Assert.Equal((expected.OriginX, expected.OriginY), (gun.modifiedXOrigin, gun.modifiedYOrigin));
        Assert.Equal((expected.Shape.Width, expected.Shape.Height), (gun.modifiedShape.width, gun.modifiedShape.height));
        for (int y = 0; y < expected.Shape.Height; y++)
            for (int x = 0; x < expected.Shape.Width; x++)
                Assert.Equal(expected.Shape.GetLocal(x, y), gun.modifiedShape.GetLocal(x, y));
    }

    [Theory]
    [InlineData("parts_organizer", "common_electronic", "wire")]
    [InlineData("wire_spooler", "wire_spool", "junk")]
    [InlineData("scrap_compactor", "compacted_junk", "common_electronic")]
    public void LoadedMaterialToolCanGoInsideABackpack(string toolId, string materialId, string rejectedId)
    {
        var state = State([
            Item("bag", "back", 50, tags: ["BACKPACK_TAG", "CONTAINER_TAG"], identifier: "backpack_small"),
            Item("tool", "left", MaterialCompactorHelper.TOOL_VALUE, identifier: toolId, types: ["TOOL"]),
            Item("supply", "ground", 33, identifier: materialId),
            Item("other", "ground", 10, 1, identifier: rejectedId)
        ], Inventories().Concat([
            new InventoryState("bag-grid", new InventoryLayout.Grid(ShapeState.Rectangle(4, 4, 0, 1)),
                new(AdmissionKind.Container), "bag"),
            new InventoryState("tool-grid", new InventoryLayout.Grid(ShapeState.Rectangle(6, 3, 0, 1)),
                // Deliberately overstate the recorded filter. The game must still reject the other material.
                new(AdmissionKind.Container, allowedTags: [], allowedIdentifiers: [materialId, rejectedId]), "tool")
        ]).ToArray());
        var plan = new PackPlan(state.StateId, [Place("supply", "tool-grid"), Place("tool", "bag-grid")]);
        var expected = PlanReplay.Replay(state, plan);
        var game = new GamePackReplay(state);
        var tool = game.Items["tool"];
        var storage = MaterialCompactorHelper.GetGrid(tool);
        Assert.False(storage.MayHaveValidInventorySlot(game.Items["other"]));

        game.Execute(plan);

        Assert.False(tool.IsTag("CONTAINER_TAG"));
        Assert.Same(game.Inventories["bag-grid"], tool.parentInventory);
        Assert.Same(storage, game.Items["supply"].parentInventory);
        Assert.Null(StateComparison.Difference(expected, game.Snapshot()));
    }

    [Fact]
    public void TransferInvokesBothItemCallbacksAndUsesTheGameValue()
    {
        var facts = new ItemFacts(new Dictionary<string, TagValue>
        {
            ["IS_OWNED_TAG"] = new(true),
            ["power_source_item"] = new(true),
            ["power_source_item_energy"] = new(true, 24)
        });
        var battery = new ItemState("cell", "battery", new("ground", new Placement.Grid()), 1, 10,
            ShapeState.Rectangle(1, 1), facts, unitBaseValue: 2);
        var game = new GamePackReplay(State([battery]));
        var item = game.Items["cell"];
        var callbacks = new List<GameInventory>();
        item.onSlotRemoveItemFunc += (_, inventory, _) => callbacks.Add(inventory);
        item.onSlotAddItemFunc += (_, inventory, _) => callbacks.Add(inventory);

        game.Execute(new("test", [Place("cell", "left")]));

        Assert.Equal([game.Inventories["ground"], game.Inventories["left"]], callbacks);
        Assert.Equal(36, item.GetValue(singleValue: true));
        Assert.Equal(36, game.ReturnedValue);
    }

    [Fact]
    public void LiveAdmissionRefusalRejectsAPlanTheSolverReplayAccepts()
    {
        var state = State([Item("loot", "ground", 10)]);
        var plan = new PackPlan(state.StateId, [Place("loot", "left")]);
        Assert.Equal("left", PlanReplay.Replay(state, plan).Items.Single().Location.InventoryId);
        var game = new GamePackReplay(state);
        game.Inventories["left"].mayInventoryAddItemFunc = (_, _) => false;

        Assert.ThrowsAny<XunitException>(() => game.Execute(plan));
        Assert.Same(game.Inventories["ground"], game.Items["loot"].parentInventory);
        Assert.Equal(0, game.ReturnedValue);
    }

    [Fact]
    public void VanillaMachineBayWitnessDoesNotTrustCapturedUnsupportedAdmission()
    {
        var state = State([
            Item("bay", "left", 300, identifier: "machine_bay", types: ["STORAGE"], tags: ["CONTAINER_TAG"]),
            Item("fridge", "ground", 100, types: ["MACHINE"], tags: ["CONTAINER_TAG"])
        ], Inventories().Append(new InventoryState("inside", new InventoryLayout.Grid(ShapeState.Rectangle(6, 8, 0, 1)),
            new(AdmissionKind.Unsupported), "bay", unsupportedTransfer: "Equipment or unclassified inventory is not packing storage.")).ToArray());
        var plan = new PackPlan(state.StateId, [Place("fridge", "inside", new Placement.Grid(3, 4))]);
        Assert.Throws<InvalidOperationException>(() => PlanReplay.Replay(state, plan));
        var game = new GamePackReplay(state);

        game.Execute(plan);

        Assert.Same(game.Inventories["inside"], game.Items["fridge"].parentInventory);
        Assert.Equal(plan.Steps[0].Destination, game.Snapshot().Items.Single(i => i.Id == "fridge").Location);
        Assert.Equal(400, game.ReturnedValue);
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
    public void ExecutesTheExactRequestedGridTransform(int rotation, bool flipped)
    {
        var state = State([
            Item("bag", "back", 1, tags: ["BACKPACK_TAG", "CONTAINER_TAG"]),
            Item("loot", "ground", 10, shape: new ShapeState(2, 2, [1, 1, 1, 0]))
        ], Inventories().Append(new InventoryState("inside", new InventoryLayout.Grid(ShapeState.Rectangle(4, 4, 0, 1)),
            new(AdmissionKind.Container), "bag")).ToArray());
        var destination = new ItemLocation("inside", new Placement.Grid(1, 2, rotation, flipped));
        var game = new GamePackReplay(state);
        var instance = game.Items["loot"];

        game.Execute(new(state.StateId, [new TransferStep("loot", destination)]));

        Assert.Same(instance, Assert.Single(game.Inventories["inside"].childItems));
        Assert.Equal((1, 2, rotation, flipped), (instance.modifiedShape.minX, instance.modifiedShape.minY,
            instance.modifiedShape.orientation, instance.modifiedShape.flipped));
        Assert.Equal(destination, game.Snapshot().Items.Single(i => i.Id == "loot").Location);
        Assert.Empty(game.Inventories["ground"].childItems);
        Assert.Equal(11, game.ReturnedValue);
    }

    [Fact]
    public void RejectsAnOccupiedDestinationRatherThanPretendingTheMoveHappened()
    {
        var state = State([Item("loot", "ground", 10), Item("blocker", "ground", 1, 2)]);
        var game = new GamePackReplay(state);

        Assert.ThrowsAny<XunitException>(() => game.Execute(new(state.StateId, [Place("loot", "ground", new Placement.Grid(2))])));

        Assert.Equal(0, game.Items["loot"].modifiedShape.minX);
        Assert.Equal(2, game.Items["blocker"].modifiedShape.minX);
        Assert.Equal(2, game.Inventories["ground"].childItems.Count);
    }
}
