using System.Reflection;
using System.Runtime.CompilerServices;
using global::Tuck.PackSolver;
using Tuck.Mod.Packing;

namespace Tuck.Mod.Tests;

// Use the actual game assembly. Reflection is confined to test fixture setup to bypass Unity rendering constructors.
[Collection("Game config")]
public partial class GameBoundaryTests
{
    private sealed class FixtureItem : GameItem
    {
        internal FixtureItem(string id, long value = 1) : base(id)
        {
            unitValue = value;
            state.EnableTag("IS_OWNED_TAG"); modifiedState = state.Clone();
            shape = new GridShapeBuilder(1, 1).SetDataFill(1); modifiedShape = shape.Clone();
        }
        public override void Validate() { }
        public override void Destroy() { }
    }
    private static T Raw<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    private static void Field(object obj, Type type, string name, object? value) =>
        type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.SetValue(obj, value);
    private static GameGridInventory Grid(params GameItem[] items) => Grid(4, 2, items);

    private static GameGridInventory Grid(int width, int height, params GameItem[] items)
    {
        var grid = Raw<GameGridInventory>();
        Field(grid, typeof(TagSystem), "<dict>k__BackingField", new Dictionary<string, TagState>());
        Field(grid, typeof(GameGridInventory), "items", items.ToList());
        Field(grid, typeof(GameGridInventory), "<inventoryShape>k__BackingField", new GridShapeBuilder(width, height) { outside = 1 }.SetDataFill(0));
        foreach (var item in items) item.parentInventory = grid;
        return grid;
    }
    private static CapturedPack Capture(GameGridInventory ground) => PackCapture.Capture(ground,
        Raw<GameSlotInventory>(), Raw<GameSlotInventory>(), Raw<GameSlotInventory>(), () => false);

    [Fact]
    public void ShippedAssembliesPassTheGamesReflectionCapabilityCheck()
    {
        // The test host has no ModLoader game-assembly registry; supply its shipped references explicitly.
        var scan = ModScanner.Scan([typeof(ModEntry).Assembly.Location, typeof(IPackSolver).Assembly.Location,
                typeof(global::Tuck.BitBoard.BitTile).Assembly.Location],
            ["netstandard", "Assembly-CSharp", "UnityEngine.CoreModule", "0Harmony", "Newtonsoft.Json", "UnityEngine.InputLegacyModule",
                "UnityEngine.UI", "UnityEngine.UIModule", "Unity.TextMeshPro", "UnityEngine.Physics2DModule", "UnityEngine.ImageConversionModule",
                "Assembly-CSharp-firstpass", "UnityEngine.AudioModule", "UnityEngine.TextRenderingModule", "UnityEngine.IMGUIModule",
                "Unity.Localization", "Unity.ResourceManager"]);
        Assert.Null(scan.Error);
        Assert.DoesNotContain("reflection-external", scan.Capabilities);
        Assert.DoesNotContain(scan.Pending, f => f.Kind == "reflection-external");
        Assert.False(scan.Refused, scan.FormatFindings());
        Assert.Empty(scan.Capabilities);
#if !DEBUG
        Assert.Null(typeof(ModEntry).Assembly.GetType("Tuck.Mod.DebugRecording.PackJson"));
        Assert.DoesNotContain(typeof(ModEntry).Assembly.GetReferencedAssemblies(), a => a.Name == "Newtonsoft.Json");
#endif
    }

    [Fact]
    public void SharedWindowInventoryIsCapturedOnceWithItsPhysicalOwner()
    {
        var bag = new FixtureItem("fanny_pack", 50);
        var contents = Grid(new FixtureItem("inside", 7));
        var window = Raw<PixelWindow>();
        Field(window, typeof(PixelWindow), "<childElement>k__BackingField", contents);
        Field(bag, typeof(GameItem), "<contentWindow>k__BackingField", window);
        Field(bag, typeof(GameItem), "<examineWindow>k__BackingField", window);
        var capture = Capture(Grid(bag));
        Assert.Equal(5, capture.State.Inventories.Count);
        var inner = Assert.Single(capture.State.Inventories, i => i.OwnerItemId != null);
        Assert.Equal(capture.State.Items.Single(i => i.Identifier == "fanny_pack").Id, inner.OwnerItemId);
        Assert.Equal(AdmissionKind.Container, inner.Admission.Kind);
        Assert.Equal(2, capture.State.Items.Count);
    }

    [Fact]
    public void CapturingMissingValueTagsDoesNotInsertThemIntoTheGame()
    {
        var item = new FixtureItem("battery", 5);
        item.modifiedState.EnableTag("power_source_item");
        int count = item.modifiedState.dict.Count;
        Assert.Equal(5, Assert.Single(Capture(Grid(item)).State.Items).UnitValue);
        Assert.Equal(count, item.modifiedState.dict.Count);
    }

    [Fact]
    public void CounterCaptureRetainsPhysicalSourcesAndTracksMovesIntoHands()
    {
        var bought = new FixtureItem("printer", 400);
        var other = new FixtureItem("furnace", 300);
        var stock = new FixtureItem("unsold", 5000);
        stock.DisableTag("IS_OWNED_TAG");
        var front = Grid(bought);
        var back = Grid(other, stock);
        stock.modifiedShape = new GridShapeBuilder(stock.shape).SetPosition(1, 0);
        // Capture must not probe or replace the live counter's callbacks.
        front.mayInventoryRemoveItemFunc = (_, _) => throw new Exception("Capture must not probe counters.");
        var callback = front.mayInventoryRemoveItemFunc;
        var left = Raw<GameSlotInventory>();
        var capture = PackCapture.Capture(Grid(), Raw<GameSlotInventory>(), left, Raw<GameSlotInventory>(), () => false,
            new Dictionary<string, GameInventory> { ["counter-front"] = front, ["counter-back"] = back });
        var state = capture.State;
        Assert.Equal(2, state.Items.Count);
        Assert.Equal(0, PlanReplay.ReturnedValue(state));
        Assert.All(state.Inventories.Where(i => i.Id.StartsWith("counter-")),
            inventory => Assert.Equal(AdmissionKind.SourceOnly, inventory.Admission.Kind));
        Assert.Same(callback, front.mayInventoryRemoveItemFunc);
        Assert.False(front.overrideLockInsert);
        var machine = state.Items.Single(i => i.Identifier == "printer");
        Assert.Equal("counter-front", machine.Location.InventoryId);
        Assert.DoesNotContain(state.Items, i => i.Identifier == "unsold");
        Assert.Same(back, stock.parentInventory);

        var expected = PlanReplay.Replay(state,
            new(state.StateId, [new(machine.Id, new(state.Roots.Left, new Placement.Slot()))]));
        // Apply only the physical containment change; Unity owns live transfer rendering.
        Field(front, typeof(GameGridInventory), "items", new List<GameItem>());
        Field(left, typeof(GameSlotInventory), "currentItem", bought);
        bought.parentInventory = left;
        Assert.Null(StateComparison.Difference(expected, PackCapture.Read(capture.Bindings, state.StateId)));
    }

    [Fact]
    public void CaptureCopiesActualObjectsAndNeverRunsAdmissionCallbacks()
    {
        var item = new FixtureItem("loot", 17);
        var ground = Grid(item);
        ground.mayInventoryAddItemFunc = (_, _) => throw new Exception("Capture must not probe.");
        int tagsBefore = item.modifiedState.dict.Count;
        var capture = Capture(ground);
        var copied = Assert.Single(capture.State.Items);
        Assert.Equal(17, copied.UnitValue);
        Assert.Equal(tagsBefore, item.modifiedState.dict.Count);
        item.unitValue = 99;
        Assert.Equal(17, copied.UnitValue);
        Assert.NotNull(StateComparison.Difference(capture.State, PackCapture.Read(capture.Bindings, capture.State.StateId)));
    }
    [Fact]
    [Trait("Category", "PackingPolicy")]
    public void CaptureDoesNotInvokeOrTreatStackCompatibilityAsATransferRestriction()
    {
        var item = new FixtureItem("loot", 17);
        item.mayStackItemFunc = (_, _) => throw new Exception("Packing must not evaluate stack compatibility.");
        var capture = Capture(Grid(item));
        Assert.Null(capture.State.Definitions["loot"].Rules.UnsupportedTransfer);
        Assert.Equal(17, Assert.Single(capture.State.Items).UnitValue);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "PackingPolicy")]
    public void ExecutorRejectsMissingReferencesBeforeAnyLiveProbe(bool missingSource)
    {
        var item = new FixtureItem("coins", 7) { unitCount = 5 };
        var ground = Grid(item);
        var capture = Capture(ground);
        var source = Assert.Single(capture.State.Items);
        var step = new TransferStep(missingSource ? "missing" : source.Id,
            new(missingSource ? capture.State.Roots.Left : "missing", new Placement.Slot()));
        // Any attempt to probe the live game before rejecting the plan would fail this test.
        item.mayInventoryRemoveItemFunc = (_, _) => throw new Exception("Must not probe an invalid plan.");
        var error = Assert.Throws<InvalidOperationException>(() =>
            PackExecutor.Execute(capture, new(capture.State.StateId, [step])));
        Assert.Contains(missingSource ? "Missing source" : "Missing destination", error.Message);
        Assert.Same(ground, item.parentInventory);
        Assert.Equal(5, item.unitCount);
    }

    [Fact]
    public void ExecutorRejectsStaleInputBeforeCallingAnyTransfer()
    {
        var item = new FixtureItem("loot", 17);
        var ground = Grid(item);
        var capture = Capture(ground);
        var plan = new PackPlan(capture.State.StateId,
            [new(Assert.Single(capture.State.Items).Id, new(capture.State.Roots.Left, new Placement.Slot()))]);
        item.unitCount = 2;
        item.mayInventoryRemoveItemFunc = (_, _) => throw new Exception("Must not probe stale input.");
        var result = PackExecutor.Execute(capture, plan);
        Assert.Equal(ExecutionStatus.StateMismatch, result.Status);
        Assert.Equal(0, result.CompletedSteps);
        Assert.Same(ground, item.parentInventory);
    }
    [Fact]
    public void CaptureAllowsTransferEffectsWithoutExecutingThem()
    {
        var item = new FixtureItem("effect");
        var ground = Grid(item);
        item.onSlotAddItemFunc += (_, _, _) => throw new Exception("Must not execute during capture.");
        item.onSlotRemoveItemFunc += (_, _, _) => throw new Exception("Must not execute during capture.");
        item.onChangeAmountItemFunc += _ => throw new Exception("Must not execute during capture.");
        ground.onSlotAddItemFunc += (_, _, _) => throw new Exception("Must not execute during capture.");
        ground.onSlotRemoveItemFunc += (_, _, _) => throw new Exception("Must not execute during capture.");
        var capture = Capture(ground);
        var state = capture.State;
        var final = PlanReplay.Replay(state, new(state.StateId,
            [new(Assert.Single(state.Items).Id, new(state.Roots.Left, new Placement.Slot()))]));
        Assert.Equal(state.Roots.Left, Assert.Single(final.Items).Location.InventoryId);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CanCollectPerformanceModuleUnlessStuck(bool stuck)
    {
        var item = new FixtureItem("system_module_performance", 70);
        ModuleHelper.InitModuleItem(item, "MODULE_TYPE_UNIVERSAL");
        if (stuck) item.EnableTag("MODULE_STUCK_TAG");
        var state = Capture(Grid(item)).State;
        var plan = new PackPlan(state.StateId,
            [new(Assert.Single(state.Items).Id, new(state.Roots.Left, new Placement.Slot()))]);
        if (stuck)
            Assert.Throws<InvalidOperationException>(() => PlanReplay.Replay(state, plan));
        else
            Assert.Equal(state.Roots.Left, Assert.Single(PlanReplay.Replay(state, plan).Items).Location.InventoryId);
    }
    [Fact]
    public void PlansWholeStacksWithoutProbingTransferCallbacks()
    {
        var item = new FixtureItem("mod_stack") { unitCount = 3 };
        item.mayInventoryAddItemFunc = (_, _) => throw new Exception("Planning must not probe.");
        item.mayInventoryRemoveItemFunc = (_, _) => throw new Exception("Planning must not probe.");
        item.isItemStateValidFunc = (_, _, _, _, _) => throw new Exception("Planning must not probe.");
        item.maxSlotAmountItemFunc = (_, _, _) => throw new Exception("Planning must not probe.");
        item.maxSlotRemoveItemFunc = (_, _, _) => throw new Exception("Planning must not probe.");
        var ground = Grid(item);
        ground.mayInventoryRemoveItemFunc = (_, _) => throw new Exception("Planning must not probe.");
        ground.minSlotAmountItemFunc = (_, _, _) => throw new Exception("Planning must not probe.");
        var left = Raw<GameSlotInventory>();
        left.mayInventoryAddItemFunc = (_, _) => throw new Exception("Planning must not probe.");
        left.isItemStateValidFunc = (_, _, _, _, _) => throw new Exception("Planning must not probe.");
        left.maxSlotAddItemFunc = (_, _, _) => throw new Exception("Planning must not probe.");
        var state = PackCapture.Capture(ground, Raw<GameSlotInventory>(), left, Raw<GameSlotInventory>(), () => false).State;
        var plan = new PackPlan(state.StateId, [new(Assert.Single(state.Items).Id, new(state.Roots.Left, new Placement.Slot()))]);
        var moved = Assert.Single(PlanReplay.Replay(state, plan).Items);
        Assert.Equal(state.Roots.Left, moved.Location.InventoryId);
        Assert.Equal(3, moved.UnitCount);
    }

    [Fact]
    public void ExecutorRechecksLivePermissionAndStopsWithoutRetrying()
    {
        var item = new FixtureItem("loot");
        var capture = Capture(Grid(item));
        var state = capture.State;
        int attempts = 0;
        item.mayInventoryRemoveItemFunc = (_, _) => { attempts++; return false; };
        var result = PackExecutor.Execute(capture,
            new(state.StateId, [new(Assert.Single(state.Items).Id, new(state.Roots.Left, new Placement.Slot()))]));
        Assert.Equal(ExecutionStatus.TransferRefused, result.Status);
        Assert.Equal(0, result.CompletedSteps);
        Assert.Equal(1, attempts);
    }
    [Fact]
    public void CapturesStuckStateOnNonModules()
    {
        var item = new FixtureItem("ordinary_item");
        item.EnableTag("MODULE_STUCK_TAG");
        var captured = Capture(Grid(item));
        var copied = Assert.Single(captured.State.Items);
        Assert.False(item.IsTag("MODULE_TAG"));
        Assert.True(copied.State.IsTag("MODULE_STUCK_TAG"));
        Assert.Null(captured.State.Definitions[item.identifier].Rules.UnsupportedTransfer);
        Assert.Throws<InvalidOperationException>(() => PlanReplay.Replay(captured.State,
            new(captured.State.StateId, [new(copied.Id, new(captured.State.Roots.Left, new Placement.Slot()))])));
    }
    [Fact]
    public void DetachedTransformsMatchTheActualGameInAllOrientations()
    {
        for (int flip = 0; flip < 2; flip++)
            for (int rotation = 0; rotation < 4; rotation++)
            {
                GridShape game = new GridShapeBuilder().SetData(new byte[] { 1, 0, 1, 1, 1, 0 }, 3).SetTransform(-2, 5, flip != 0, rotation);
                var copy = new PlacedShape(PackCapture.Shape(game), PackCapture.Transform(game));
                for (int y = 0; y < game.height; y++)
                    for (int x = 0; x < game.width; x++) Assert.Equal(game.ForwardTransform(x, y), copy.Forward(x, y));
            }
    }
    [Fact]
    public void NonMutatingValueCaptureMatchesGameValueAcrossRelevantFields()
    {
        var random = new Random(418);
        for (int sample = 0; sample < 100; sample++)
        {
            var item = new FixtureItem("value", random.Next(500)) { unitBaseValue = random.Next(100) };
            foreach (var tag in new[] { "power_source_item", "amenities", "armor_item", "LIQUID_CONTAINER_TAG", "ORGAN_ITEM_TAG", "not_purchased" })
                item.modifiedState.GetTag(tag).SetEnabled(random.Next(2) == 1);
            foreach (var tag in new[] { "power_source_item_energy", "POWER_SOURCE_ITEM_VALUE_PERCENT_INT", "amenities", "amenities_use",
                         "current_armor_value", "current_max_armor_value", "armor_efficiency", "LIQUID_CONTAINER_CURRENT", "ORGAN_HEALTH_INT", "ORGAN_HEALTH_MAX_INT" })
                item.modifiedState.GetTag(tag).SetInt(random.Next(1, 100));
            Assert.Equal(item.GetValue(singleValue: true), StateView.Value(item.unitValue, item.unitBaseValue, PackCapture.Facts(item.modifiedState, item)));
        }
    }
    [Fact]
    public void CapturedAssembliesMatchGameHelpersAndBaseAnchors()
    {
        var registry = typeof(DirectoryMaster).GetField("singletonInstance", BindingFlags.NonPublic | BindingFlags.Static)!;
        var previous = registry.GetValue(null);
        try
        {
            DirectoryMaster.Reset();
            typeof(Directory<GameItem>).GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(Raw<GunModDirectory>(), null);
            CheckGunAttachments();
        }
        finally { registry.SetValue(null, previous); }
    }

    private static void CheckGunAttachments()
    {
        (string Id, Func<GameItem, GameItem, GridShapeBuilder> Shape)[] rules =
        [
            ("silencer2", GunModDirectory.SetSilencerAdvShape), ("silencer_makeshift", GunModDirectory.SetSilencerMakeshiftShape),
            ("barrel", GunModDirectory.SetBarrelShape), ("compensator", GunModDirectory.SetCompensatorShape),
            ("grip", GunModDirectory.SetGripShape), ("mag_10mm_ext", GunModDirectory.Set10MMMagExtShape),
            ("mag_10mm_smg_box", GunModDirectory.SetSMGMagShape), ("mag_22_ext", GunModDirectory.Set22MagExtShape),
            ("stock", GunModDirectory.SetStockShape), ("short_stock", GunModDirectory.SetShortStockShape)
        ];
        foreach (var rule in rules)
            foreach (var parentId in new[] { "smg", "shotgun", "printed_gun", "handmade_pistol", "heavy_handmade_pistol", "glock_receiver", "unrelated" })
                for (int flip = 0; flip < 2; flip++)
                    for (int rotation = 0; rotation < 4; rotation++)
                    {
                        var parent = new FixtureItem(parentId);
                        parent.EnableTag(GunHelper.ADV_GUN_TAG);
                        parent.shape = new GridShapeBuilder(7, 2).SetDataFill(1);
                        parent.modifiedShape = new GridShapeBuilder(parent.shape).SetTransform(5, 6, flip != 0, rotation);
                        var child = new FixtureItem(rule.Id);
                        child.EnableTag(GunModHelper.WEAPON_MOD_TAG);
                        child.shape = new GridShapeBuilder(2, 1).SetDataFill(1); child.modifiedShape = child.shape.Clone();
                        child.parentItemShapeModifierForItemFunc = (i, _, _, _, _, p) => rule.Shape(p, i);
                        var inner = Grid(child);
                        var window = Raw<PixelWindow>();
                        Field(window, typeof(PixelWindow), "<childElement>k__BackingField", inner);
                        Field(parent, typeof(GameItem), "<contentWindow>k__BackingField", window);
                        parent.SyncModifiedState();
                        // Bind after computing the factory fallback so the fixture needs no Unity resources.
                        GunModPlacements.BindFully(child);
                        var captured = Capture(Grid(parent));
                        var copied = captured.State.Items.Single(i => i.Identifier == parentId);
                        var effective = new StateView(captured.State).Effective(copied.Id);
                        Assert.True(StateComparison.SameShape(PackCapture.Shape(parent.modifiedShape), effective.Shape));
                        Assert.Equal(parent.modifiedXOrigin, effective.OriginX); Assert.Equal(parent.modifiedYOrigin, effective.OriginY);
                        Assert.Equal(new Placement.Grid(5, 6, rotation, flip != 0), copied.Location.Placement);
                        Assert.Equal(PackCapture.Transform(parent.modifiedShape), new StateView(captured.State).Placed(copied.Id).Transform);
                    }
    }
#if DEBUG
    [Fact]
    public void CaptureSeparatesEffectiveObservationsFromBaseFacts()
    {
        var item = new FixtureItem("battery", 5);
        item.modifiedState.EnableTag("power_source_item");
        item.modifiedState.GetTag("power_source_item_energy").SetInt(20);
        var capture = Capture(Grid(item));
        var copied = Assert.Single(capture.State.Items);
        Assert.False(copied.State.IsTag("power_source_item"));
        Assert.Equal(5, new StateView(capture.State).Effective(copied.Id).UnitValue);
        Assert.Equal(25, Assert.Single(capture.Observations).UnitValue);
        Assert.Single(Tuck.Mod.DebugRecording.ItemObservation.Differences(capture.State, capture.Observations));
    }
#endif
}
