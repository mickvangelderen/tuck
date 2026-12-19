namespace Tuck.PackSolver.Tests;

// Restore recorded facts and use Assembly-CSharp to validate each proposed move.
// Keep this independent of TransferSimulation, StateView, PlanReplay and PackExecutor.
internal sealed class GamePackReplay
{
    private readonly PackState initial;
    private readonly List<GraphNodeStorage> unknownEffects = new();
    private readonly HashSet<string> factoryStorage = new();
    private readonly Dictionary<string, ItemFacts> initialFacts = new();
    internal Dictionary<string, GameItem> Items { get; } = new();
    internal Dictionary<string, GameInventory> Inventories { get; } = new();

    internal GamePackReplay(PackState state)
    {
        initial = state;
        foreach (var inventory in state.Inventories)
        {
            GameInventory instance = inventory.Layout is InventoryLayout.Grid grid
                ? GameFixtures.Grid(Shape(grid.Cells))
                : GameFixtures.Slot(((InventoryLayout.Slot)inventory.Layout).Orientation);
            instance.identifier = inventory.Id;
            instance.overrideLockInsert = inventory.OverrideLockInsert;
            instance.overrideLockRemove = inventory.OverrideLockRemove;
            var quantity = inventory.Quantity;
            if (quantity.Maximum is int maximum) instance.maxSlotAmountItemFunc = (_, _, _) => maximum;
            if (quantity.Minimum > 0) instance.minSlotAmountItemFunc = (_, _, _) => quantity.Minimum;
            if (quantity.MaxAdd < int.MaxValue) instance.maxSlotAddItemFunc = (_, _, _) => quantity.MaxAdd;
            if (quantity.MaxRemove < int.MaxValue) instance.maxSlotRemoveItemFunc = (_, _, _) => quantity.MaxRemove;
            if (inventory.UnsupportedParentEffects) unknownEffects.Add(instance);
            Inventories.Add(inventory.Id, instance);
        }
        foreach (var item in state.Items)
        {
            var rules = state.Definitions[item.Identifier].Rules;
            var quantity = rules.Quantity;
            var instance = new GameFixtures.FixtureItem(item.Identifier, Shape(item.Shape), item.UnitCount)
            { unitValue = item.UnitValue, unitBaseValue = item.UnitBaseValue };
            foreach (var tag in item.State.Tags)
                instance.state.GetTag(tag.Key).SetEnabled(tag.Value.Enabled).SetInt(tag.Value.Int);
            instance.modifiedState = instance.state.Clone();
            instance.itemTypes.AddRange(item.State.Types);
            if (quantity.Maximum is int maximum) instance.maxSlotAmountItemFunc = (_, _, _) => maximum;
            if (quantity.Minimum > 0) instance.minSlotAmountItemFunc = (_, _, _) => quantity.Minimum;
            if (quantity.MaxAdd < int.MaxValue) instance.maxSlotAddItemFunc = (_, _, _) => quantity.MaxAdd;
            if (quantity.MaxRemove < int.MaxValue) instance.maxSlotRemoveItemFunc = (_, _, _) => quantity.MaxRemove;
            if (rules.UnsupportedParentState || rules.ParentShape == ParentShapeRule.Unsupported)
                unknownEffects.Add(instance);
            Items.Add(item.Id, instance);
        }
        foreach (var group in state.Inventories.Where(i => i.OwnerItemId != null).GroupBy(i => i.OwnerItemId!))
        {
            GameFixtures.Contents(Items[group.Key], group.Select(i => Inventories[i.Id]).ToArray());
        }
        foreach (var inventory in state.Inventories) SetAdmission(inventory);
        // Restoring a snapshot may require inserting equipment into a locked slot.
        foreach (var item in state.Items)
        {
            var instance = Items[item.Id];
            instance.modifiedShape = At(instance, item.Location);
            Assert.True(Inventories[item.Location.InventoryId].UncheckedAccept(instance), $"Cannot restore {item.Id}.");
        }
        foreach (var item in state.Items)
            if (state.Definitions[item.Identifier].Rules.ParentShape == ParentShapeRule.GunAttachment)
                GameFixtures.Attachment(Items[item.Id]);
        foreach (var item in state.Items)
        {
            var instance = Items[item.Id];
            instance.ValidateShapeState();
            Assert.Equal(item.Location, Location(instance));
            initialFacts.Add(item.Id, Facts(instance));
        }
    }

    private void SetAdmission(InventoryState inventory)
    {
        var instance = Inventories[inventory.Id];
        var owner = inventory.OwnerItemId == null ? null : Items[inventory.OwnerItemId];
        var rule = inventory.Admission;
        // Reconstruct known game factories independently, even if capture classified the bay incorrectly.
        if (owner?.identifier is "machine_bay" or "machine_bay_ext" && instance is GameGridInventory
            && owner.contentWindow?.child == instance)
        {
            GameFixtures.MachineBay(instance, owner);
            factoryStorage.Add(inventory.Id);
            return;
        }
        switch (rule.Kind)
        {
            case AdmissionKind.Container when owner != null && MaterialCompactorHelper.TOOL_IDS.Contains(owner.identifier)
                && MaterialCompactorHelper.GetGrid(owner) == instance:
                GameFixtures.MaterialTool(instance, owner);
                break;
            case AdmissionKind.Container:
                ContainerHelper.InitContainerItem(instance, owner!, rule.AllowedTags?.ToList(), rule.AllowedIdentifiers?.ToList());
                break;
            case AdmissionKind.MachineBay:
                GameFixtures.MachineBay(instance, owner!);
                break;
            case AdmissionKind.Toolbox:
                // InitToolbox also refreshes sprites and labels and resets the unlocked count.
                instance.mayInventoryAddItemFunc = (item, _) => rule.SlotIndex < ToolboxHelper.GetUnlockedSlots(owner!)
                    && GeneralHelper.IsItemOwned(item) && ToolboxHelper.IsToolboxCompatible(item);
                break;
            case AdmissionKind.Backpack:
                ContainerHelper.AllowOnlyTaggedItem(instance, "BACKPACK_TAG", ownedOnly: true);
                break;
            case AdmissionKind.Ground:
                GameFixtures.GroundRules((GameGridInventory)instance, rule.AllowsHazardousWaste);
                break;
            case AdmissionKind.Owned:
                ContainerHelper.AllowOnlyOwnedItems(instance);
                break;
            case AdmissionKind.Tagged:
                ContainerHelper.AllowOnlyTaggedItemsOr(instance, rule.AllowedTags?.ToArray() ?? [], ownedOnly: true);
                break;
            case AdmissionKind.SourceOnly:
            case AdmissionKind.Unsupported:
                // The game admits owned hoppers before consulting a grid's admission callback.
                // A source-only counter must refuse every insertion, including hoppers.
                instance.overrideLockInsert = true;
                break;
            default: throw new NotSupportedException($"No game fixture for {rule.Kind}.");
        }
    }

    internal void Execute(PackPlan plan)
    {
        Assert.Equal(initial.StateId, plan.InitialStateId);
        foreach (var step in plan.Steps)
        {
            var item = Items[step.SourceItemId];
            var destination = Inventories[step.Destination.InventoryId];
            // Recorded flags alone cannot reconstruct arbitrary parent effects.
            if (unknownEffects.Any(node => node == item || node == destination || GraphUtils.FindParentEquals(node, item)
                || GraphUtils.FindParentEquals(item, node) || GraphUtils.FindParentEquals(destination, node)))
                throw new NotSupportedException("Cannot replay unknown parent effects.");
            var source = initial.Inventories.Single(i => Inventories[i.Id] == item.parentInventory);
            var target = initial.Inventories.Single(i => Inventories[i.Id] == destination);
            Assert.True(IsPackingStorage(source) && IsPackingStorage(target), "Packing cannot reconfigure equipment.");
            Assert.NotEqual(AdmissionKind.Toolbox, source.Admission.Kind);
            Assert.Null(initial.Definitions[item.identifier].Rules.UnsupportedTransfer);
            AssertSupportedTransfer(source);
            AssertSupportedTransfer(target);
            Assert.False(GeneralHelper.IsItemLocked(item) || item.IsTag("MODULE_STUCK_TAG")
                || item.IsTag("DEBRIS_PILE_TAG") || item.IsTag("ITEM_BEHIND_LOCK_TAG"));
            Assert.DoesNotContain(Items.Values, child => ItemPinHelper.IsPinned(child)
                && (ReferenceEquals(child, item) || GraphUtils.FindParentEquals(child, item)));
            Assert.True(GeneralHelper.IsItemEffectivelyOwned(item) && item.MayRemove(), $"Cannot remove {step.SourceItemId}.");
            var slot = destination.TryInventorySlot(item, item.unitCount, At(item, step.Destination));
            Assert.NotNull(slot);
            Assert.Same(item, slot.item);
            Assert.Same(destination, slot.inventory);
            Assert.Null(slot.targetItem);
            Assert.True(slot.numTransfer >= item.unitCount,
                $"Game refused {step.SourceItemId} -> {step.Destination.InventoryId}.");
            int count = item.unitCount;
            Assert.Equal(count, slot.TryAcceptOnce(count));
            Assert.Equal(count, item.unitCount);
            Assert.Same(destination, item.parentInventory);
            Assert.Equal(step.Destination, Location(item));
        }
    }

    private bool IsPackingStorage(InventoryState inventory) => factoryStorage.Contains(inventory.Id) || inventory.OwnerItemId == null
        || inventory.Admission.Kind is AdmissionKind.Container or AdmissionKind.Toolbox or AdmissionKind.MachineBay;

    private void AssertSupportedTransfer(InventoryState inventory)
    {
        // A missing classification cannot override a known vanilla factory in the independent runner.
        if (factoryStorage.Contains(inventory.Id)
            && inventory.UnsupportedTransfer == "Equipment or unclassified inventory is not packing storage.") return;
        Assert.Null(inventory.UnsupportedTransfer);
    }

    internal long ReturnedValue => Items.Values.Where(IsReturned).Sum(item =>
        checked(PackValue.UnitValue(item.identifier, item.GetValue(singleValue: true)) * item.unitCount));

    private bool IsReturned(GameItem item)
    {
        while (item.parentInventory.GetParentItem() is GameItem parent) item = parent;
        return new[] { initial.Roots.Backpack, initial.Roots.Left, initial.Roots.Right }
            .Any(id => Inventories[id] == item.parentInventory);
    }

    internal PackState Snapshot() => new(initial.StateId, initial.Roots, initial.Items.Select(original =>
    {
        var item = Items[original.Id];
        Assert.Equal(original.UnitCount, item.unitCount);
        Assert.Equal(original.UnitValue, item.unitValue);
        Assert.Equal(original.UnitBaseValue, item.unitBaseValue);
        Assert.True(StateComparison.SameFacts(initialFacts[original.Id], Facts(item)), $"Facts changed for {original.Id}.");
        var assembled = original.Assembled == null ? null
            : new GunFootprint(Shape(item.modifiedShape), item.modifiedXOrigin, item.modifiedYOrigin);
        return new ItemState(original.Id, item.identifier, Location(item), item.unitCount, item.unitValue,
            Shape(item.shape), original.State, item.unitBaseValue, assembled);
    }), initial.Inventories, initial.Definitions.Values);

    private ItemLocation Location(GameItem item)
    {
        string id = Inventories.Single(pair => pair.Value == item.parentInventory).Key;
        if (item.parentInventory is GameSlotInventory) return new(id, new Placement.Slot());
        var shape = item.modifiedShape;
        var a = shape.ForwardTransform(item.modifiedXOrigin, item.modifiedYOrigin);
        var b = shape.ForwardTransform(item.modifiedXOrigin + item.shape.width - 1, item.modifiedYOrigin + item.shape.height - 1);
        return new(id, new Placement.Grid(Math.Min(a.Item1, b.Item1), Math.Min(a.Item2, b.Item2), shape.orientation, shape.flipped));
    }

    private GridShape At(GameItem item, ItemLocation location)
    {
        if (location.Placement is not Placement.Grid grid)
            return new GridShapeBuilder(item.modifiedShape).SetTransform(0, 0, false,
                ((GameSlotInventory)Inventories[location.InventoryId]).defaultOrientation);
        var shape = new GridShapeBuilder(item.modifiedShape).SetTransform(0, 0, grid.Flipped, grid.Orientation);
        var a = ((GridShape)shape).ForwardTransform(item.modifiedXOrigin, item.modifiedYOrigin);
        var b = ((GridShape)shape).ForwardTransform(item.modifiedXOrigin + item.shape.width - 1, item.modifiedYOrigin + item.shape.height - 1);
        return shape.SetPosition(grid.X - Math.Min(a.Item1, b.Item1), grid.Y - Math.Min(a.Item2, b.Item2));
    }

    private static GridShape Shape(ShapeState shape) => new GridShapeBuilder().SetData(shape.Cells.ToArray(), shape.Width)
        .SetDataOutside(shape.OutsideBounds);

    private static ShapeState Shape(GridShape shape) => new(shape.width, shape.height,
        Enumerable.Range(0, shape.width * shape.height).Select(n => shape.GetLocal(n % shape.width, n / shape.width)),
        shape.GetLocal(-1, -1));

    private static ItemFacts Facts(GameItem item) => new(item.state.dict
        .Where(p => p.Value.valueEnabled || p.Value.valueInt != 0)
        .Select(p => new KeyValuePair<string, TagValue>(p.Key, new(p.Value.valueEnabled, p.Value.valueInt))), item.itemTypes);

    internal static PackState Replay(PackState initial, PackPlan plan)
    {
        var instance = new GamePackReplay(initial);
        instance.Execute(plan);
        return instance.Snapshot();
    }

    internal static bool IsReturned(PackState state, string itemId)
    {
        var instance = new GamePackReplay(state);
        return instance.IsReturned(instance.Items[itemId]);
    }
}
