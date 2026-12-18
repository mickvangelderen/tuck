using System.Reflection;
using System.Runtime.CompilerServices;

namespace Tuck.PackSolver.Tests;

// A plain .NET runner has no RenderHandler. Supply the fields used by the game's
// inventory logic, without constructing any Unity views or replacing transfers.
internal static class GameFixtures
{
    static GameFixtures()
    {
        // The solver suite has its own test host. The game reads gridSize when probing
        // slots, queues overlay refreshes on removal, and tracks window roots on attach.
        UISettings.current = Raw<UISettings>();
        UISettings.current.gridSize = 16;
        OverlayHandler.current = Raw<OverlayHandler>();
        typeof(GraphHandler).GetProperty(nameof(GraphHandler.windowGraphNodeRoots))!
            .SetValue(null, new List<GraphNodeWindow>());

        // The headless host cannot load Unity resources. Supply the rows exercised here
        // from 101-Rev5 Data/gun_mod_placements and let the game bind its own callbacks.
        typeof(Directory<GameItem>).GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(Raw<GunModDirectory>(), null);
        typeof(GunModPlacements).GetField("vanillaLoaded", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, true);
        GunModPlacements.Register("fixture", new() { gun = "decker_smg", mod = "double_barrel_stock",
            blocked = true, cellsX = -2, cellsW = 2, cellsH = 2 });
        GunModPlacements.Register("fixture", new() { gun = "double_barrel_shotgun", mod = "double_barrel_stock",
            cellsX = -3, cellsW = 4, cellsH = 2 });
        GunModPlacements.Register("fixture", new() { gun = "decker_smg", mod = "grip_express",
            cellsX = 4, cellsY = 2, cellsW = 1, cellsH = 1 });
        GunModPlacements.Register("fixture", new() { gun = "decker_smg", mod = "scope_compact", sprite = "compact_scope_view" });
        GunModPlacements.Register("fixture", new() { gun = "double_barrel_shotgun", mod = "short_stock",
            blocked = true, sprite = "short_stock_view" });
        GunModPlacements.Register("fixture", new() { gun = "double_barrel_shotgun", mod = "double_barrel_pistol_grip",
            cellsX = -1, cellsW = 2, cellsH = 3 });
        GunModPlacements.Register("fixture", new() { gun = "stinger_smg", mod = "mag_22",
            cellsX = 4, cellsY = 2, cellsW = 1, cellsH = 1 });
        GunModPlacements.Register("fixture", new() { gun = "stinger_smg", mod = "mag_22_high",
            cellsX = 4, cellsY = 2, cellsW = 1, cellsH = 1 });
        GunModPlacements.Register("fixture", new() { gun = "stinger_smg", mod = "mag_22_ext",
            cellsX = 4, cellsY = 2, cellsW = 1, cellsH = 2 });
        _ = GunModPlacements.Sources;
    }

    internal sealed class FixtureItem : GameItem
    {
        internal FixtureItem(string id, GridShape mask, int count = 1) : base(id)
        {
            unitCount = count;
            shape = mask.Clone();
            modifiedShape = mask.Clone();
        }
        public override void Validate() { }
        public override void Destroy() => throw new InvalidOperationException("Packing must preserve every item.");
    }

    private sealed class GridInventory() : GameGridInventory(1, 1)
    {
        public override void Validate() { }
    }

    private sealed class SlotInventory : GameSlotInventory
    {
        public override void Validate() { }
    }

    private static T Raw<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    private static void Set<T>(T obj, string property, object value) =>
        typeof(T).GetProperty(property)!.SetValue(obj, value);
    private static void Field<T>(T obj, string name, object value) =>
        (typeof(T).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new MissingFieldException(typeof(T).FullName, name)).SetValue(obj, value);

    internal static GameGridInventory Grid(GridShape cells)
    {
        GameGridInventory grid = Raw<GridInventory>();
        Set<TagSystem>(grid, nameof(TagSystem.dict), new Dictionary<string, TagState>());
        Field(grid, "items", new List<GameItem>());
        Set(grid, nameof(grid.inventoryShape), cells);
        return grid;
    }

    internal static GameGridInventory Grid(int width, int height) =>
        Grid(new GridShapeBuilder(width, height).SetDataFill(0).SetDataOutside(1));

    internal static GameSlotInventory Slot(int orientation = 0)
    {
        GameSlotInventory slot = Raw<SlotInventory>();
        Set<TagSystem>(slot, nameof(TagSystem.dict), new Dictionary<string, TagState>());
        Field(slot, nameof(slot.defaultOrientation), orientation);
        return slot;
    }

    internal static void Contents(GameItem owner, params GameInventory[] inventories)
    {
        var window = Raw<PixelWindow>();
        Set(window, nameof(window.parentItems), new List<GameItem>());
        owner.SetContentWindow(window);
        if (inventories.Length == 1)
        {
            Set(window, nameof(window.childElement), inventories[0]);
            Assert.True(inventories[0].AddParent(window));
            return;
        }

        var row = Raw<MachineryPanelRow>();
        var panels = new List<MachineryPanel>();
        foreach (var inventory in inventories)
        {
            var panel = Raw<MachineryPanel>();
            Set(panel, nameof(panel.content), inventory);
            panels.Add(panel);
            Assert.True(inventory.AddParent(row));
        }
        Field(row, "panels", panels);
        Set(window, nameof(window.childElement), row);
        Assert.True(row.AddParent(window));
    }

    // CreateTool gives its grid a material filter without marking the tool as a container.
    internal static void MaterialTool(GameInventory storage, GameItem tool)
    {
        var method = typeof(MaterialCompactorHelper).GetMethod("IsStoredByTool", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingMethodException(nameof(MaterialCompactorHelper), "IsStoredByTool");
        var accepts = method.CreateDelegate<Func<string, string, bool>>();
        tool.SetGameItemType("TOOL");
        tool.EnableTag(MaterialCompactorHelper.TOOL_TAG);
        storage.mayInventoryAddItemFunc = (item, _) => GeneralHelper.IsItemOwned(item)
            && accepts(tool.identifier, item.identifier);
    }

    // The recording supplies the location flag in place of MapUIManager.Instance.Current.
    internal static void GroundRules(GameGridInventory ground, bool allowsHazardousWaste)
    {
        ground.mayInventoryAddItemFunc = (item, _) => GeneralHelper.IsItemOwned(item)
            && (allowsHazardousWaste || !GeneralHelper.IsHazardousWaste(item));
    }

    // The complete factories also construct rendered inventory windows and sprites.
    // Bind their capture-free rule callbacks directly by factory and signature.
    private static T Callback<T>(Type directory, string factory) where T : Delegate
    {
        var signature = typeof(T).GetMethod("Invoke")!;
        var parameters = signature.GetParameters().Select(p => p.ParameterType).ToArray();
        const BindingFlags methods = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        var callback = directory.GetNestedTypes(BindingFlags.NonPublic)
            .SelectMany(type => type.GetMethods(methods))
            .SingleOrDefault(m => m.Name.StartsWith("<" + factory + ">", StringComparison.Ordinal)
                && m.ReturnType == signature.ReturnType
                && m.GetParameters().Select(p => p.ParameterType).SequenceEqual(parameters))
            ?? throw new MissingMethodException(directory.Name, factory + " callback");
        if (callback.IsStatic) return callback.CreateDelegate<T>();

        var target = callback.DeclaringType!;
        if (target.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Length != 0)
            throw new NotSupportedException($"{directory.Name}.{factory} callback requires captured state.");
        return callback.CreateDelegate<T>(Activator.CreateInstance(target, nonPublic: true));
    }

    internal static void MachineBay(GameInventory inventory, GameItem bay)
    {
        ContainerHelper.InitContainerItem(inventory, bay);
        bay.SetGameItemType("STORAGE");
        inventory.mayInventoryAddItemFunc = Callback<Func<GameItem, GameInventory, bool>>(typeof(ShipSystemDirectory),
            bay.identifier == "machine_bay_ext" ? "MachineBayExt" : "MachineBay");
    }

    internal static void Attachment(GameItem item)
    {
        string? factory = item.identifier switch
        {
            "silencer" => "CreateSilencer",
            "silencer2" => "CreateSilencerAdv",
            "silencer_makeshift" => "CreateSilencerMakeshift",
            "barrel" => "CreateBarrel",
            "compensator" => "CreateCompensator",
            "bipod" => "CreateBipod",
            "gl" => "CreateGL",
            "grip" => "CreateGrip",
            "mag_10mm_ext" => "Create10MMMagExt",
            "mag_10mm_smg" => "Create10MMMagSMG",
            "mag_10mm_smg_high" => "Create10MMMagSMGHigh",
            "mag_10mm_smg_box" => "Create10MMMagSMGBox",
            "mag_22_ext" => "Create22MagExt",
            "stock" => "CreateStock",
            "short_stock" => "CreateShortStock",
            "double_barrel_stock" or "double_barrel_pistol_grip" or "grip_express" or "scope_compact"
                or "mag_22" or "mag_22_high" => null,
            _ => throw new NotSupportedException("Unknown gun attachment " + item.identifier)
        };
        if (factory != null)
            item.parentItemShapeModifierForItemFunc =
                Callback<Func<GameItem, GameInventory, SlotMarker, GridShape, TagSystem, GameItem, GridShape>>(typeof(GunModDirectory), factory);
        GunModHelper.UsePlacementTable(item);
    }
}
