using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using static Tuck.Mod.ItemWarningPreset;

namespace Tuck.Mod.Tests;

[Collection("Game config")]
public class ItemWarningPresetTests
{
    [Fact]
    public void PresetContainsWarningMachinesChargeStepsAndTheRequestedSuppliesOnce()
    {
        var contents = Contents().ToArray();
        Assert.Equal(46, contents.Length);
        Assert.Single(contents, entry => entry.Id == ReloadDirectory.USED_CASING_22_ID);
        Assert.Equal("ruined_machine_small", Assert.Single(contents, entry => entry.Sample == Sample.StrippedHull).Id);
        Assert.Equal(new[] { Sample.Rounds, Sample.Cleaning }, contents.Where(e => e.Id == "ammo_press").Select(e => e.Sample));
        Assert.Single(contents, entry => entry.Id == HopperHelper.OUTLET_ID);
        Assert.Equal(new[] { "hydroponic", "printer", "furnace", "plant_dna_manipulator", "desequencer", "moisture_farm",
            "water_purifier", "evaporator", "wine_rack", "ras", "recharger", "bottle_printer" }, MachineIds);
        foreach (var id in MachineIds)
        {
            Assert.Equal(id is not ("bottle_printer" or "recharger" or "wine_rack"), MissingIngredients.Supports(new Item(id)));
            Assert.Single(contents, entry => entry.Id == id);
        }
        Assert.Equal(Enumerable.Range(0, 11).Select(i => (int?)(i * 10)),
            contents.Where(e => e.Id == "energy_credit").Select(e => e.Charge));
        Assert.Equal(3, contents.Count(e => e.Id == "metal_ingot"));
        Assert.Equal(3, contents.Count(e => e.Id == "scrap_metal"));
        Assert.Equal("gamblers_coin", Assert.Single(contents, e => e.Sample == Sample.Stolen).Id);
        var seeds = PlantRegistry.All.Select(p => p.id).ToHashSet();
        Assert.Equal("nutrifruit_seed", Assert.Single(contents, e => seeds.Contains(e.Id)).Id);
        Assert.Equal(new[] { Sample.Normal, Sample.WrittenDna }, contents.Where(e => e.Id == "plant_dna_disk").Select(e => e.Sample));
        Assert.Equal("fast_grower", DnaTrait);
        Assert.Single(contents, e => e.Id == "printer_chip_internal_springs_improved");
        Assert.Equal(new[] { Sample.EmptyBottle, Sample.BaseWater }, contents.Where(e => e.Id == "large_bottled_water").Select(e => e.Sample));
        Assert.Equal(FishSpecies.Tilapia, Fish);
        Assert.Equal(Fish.fishIdentifier, Assert.Single(contents, e => e.Sample == Sample.AdultFish).Id);
        Assert.Equal(new[] { Sample.Normal, Sample.FertilizedRoe }, contents.Where(e => e.Id == Fish.roeIdentifier).Select(e => e.Sample));
        Assert.Single(contents, e => e.Id == "crypto_module_sec");
        Assert.Single(contents, e => e.Id == "blank_keycard");
        Assert.DoesNotContain(contents, e => e.Id is "blender" or "heating_plate" or "chem_finisher");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(50)]
    [InlineData(95)]
    [InlineData(100)]
    public void OneOutletHopperCrossesTheSelectedThresholdOnEitherPreparedPress(int percent)
    {
        var previous = UISettings.current;
        try
        {
            UISettings.current = Raw<UISettings>();
            UISettings.current.gridSize = 16;
            foreach (var sample in new[] { Sample.Rounds, Sample.Cleaning })
            {
                var powder = Grid(4, 4, "powder");
                var rounds = Grid(6, 4);
                var cleaned = Grid(8, 3);
                rounds.mayInventoryAddItemFunc = cleaned.mayInventoryAddItemFunc = (_, _) => AmmoPressHelper.IsProducing;
                var press = Press(Grid(1, 1), Grid(4, 4, "projectile"), powder, Grid(6, 4, "casing"), Grid(6, 4, "primer"), rounds, Grid(4, 4), cleaned);
                ConfigurePress(press, sample, percent, Create);
                if (sample == Sample.Rounds)
                {
                    Assert.Equal(new[] { 1, 1 }, powder.childItems.Select(AmmoPressHelper.GetUsesLeft));
                    Assert.False(powder.childItems[0].modifiedShape.Intersects(powder.childItems[1].modifiedShape));
                }
                else Assert.Empty(powder.childItems);
                var tray = sample == Sample.Rounds ? rounds : cleaned;
                Assert.Empty(sample == Sample.Rounds ? cleaned.childItems : rounds.childItems);
                Assert.Equal(Math.Clamp((24 * percent + 99) / 100 - 1, 0, 20), tray.childItems.Count);
                Assert.False(OutputCapacity.GridAtThreshold(tray, percent));
                var hopper = Create(HopperHelper.OUTLET_ID);
                hopper.EnableTag(HopperHelper.OUTLET_TAG);
                var slot = tray.TryInventorySlot(hopper, hopper.modifiedShape);
                Assert.Equal(1, slot.TryAcceptOnce(1));
                Assert.True(OutputCapacity.GridAtThreshold(tray, percent));
                MissingIngredients.Items(tray).Remove(hopper);
                Assert.False(OutputCapacity.GridAtThreshold(tray, percent));
            }
        }
        finally { UISettings.current = previous; }
    }

    private static Item Create(string id)
    {
        var (width, height) = id switch
        {
            "gun_powder" => (2, 3), "primer" => (3, 2), "casing_box_22" => (4, 3), "small_pistol_ammo" => (1, 1), _ => (2, 2)
        };
        var item = new Item(id);
        item.SetShape(new GridShapeBuilder(width, height).SetDataFill(1));
        GeneralHelper.SetItemOwned(item);
        switch (id)
        {
            case "gun_powder": AmmoPressHelper.InitComponent(item, "powder", 90, uses: 60); break;
            case "projectile_22": AmmoPressHelper.InitProjectile(item, 40, 22, "small_pistol_ammo", 20, 2); break;
            case "casing_box_22": AmmoPressHelper.InitComponent(item, "casing", 80, 22); break;
            case "primer": AmmoPressHelper.InitComponent(item, "primer", 50, uses: 50); break;
        }
        return item;
    }

    private static Item Press(params GameInventory[] grids)
    {
        var row = Raw<MachineryPanelRow>();
        var panels = grids.Select(grid =>
        {
            var panel = Raw<MachineryPanel>();
            AccessTools.Property(typeof(MachineryPanel), nameof(panel.content)).SetValue(panel, grid);
            return panel;
        }).ToList();
        AccessTools.Field(typeof(MachineryPanelRow), "panels").SetValue(row, panels);
        var window = Raw<PixelWindow>();
        AccessTools.Property(typeof(PixelWindow), nameof(window.childElement)).SetValue(window, row);
        var press = new Item("ammo_press");
        AccessTools.Property(typeof(GameItem), nameof(press.contentWindow)).SetValue(press, window);
        return press;
    }

    private static Tray Grid(int width, int height, string? kind = null)
    {
        var grid = Raw<Tray>();
        AccessTools.Property(typeof(TagSystem), nameof(grid.dict)).SetValue(grid, new Dictionary<string, TagState>());
        AccessTools.Field(typeof(GameGridInventory), "items").SetValue(grid, new List<GameItem>());
        AccessTools.Property(typeof(GameGridInventory), nameof(grid.inventoryShape)).SetValue(grid,
            new GridShapeBuilder(width, height).SetDataOutside(1));
        if (kind != null) grid.mayInventoryAddItemFunc = (item, _) => AmmoPressHelper.MayEnterGrid(item, kind);
        return grid;
    }

    private static T Raw<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

    private sealed class Tray() : GameGridInventory(1, 1)
    {
        public override void Validate() { }
        public override bool UncheckedAccept(GameItem item)
        {
            item.parentInventory = this;
            MissingIngredients.Items(this).Add(item);
            return true;
        }
    }

    [Fact]
    public void PresetTurnsMachinesOnWithoutConfiguringManualRecipes()
    {
        var machine = new Item("hydroponic");
        machine.EnableTag(MachineryHelper.MACHINERY_TAG);
        machine.ModifyTag(MachineryHelper.IS_MACHINERY_POWERED, t => t.Enable().SetBool(false));
        ConfigureMachine(machine);
        Assert.True(MachineryHelper.IsMachineryToggleOn(machine));
        var finisher = new Item("chem_finisher");
        ConfigureMachine(finisher);
        Assert.False(finisher.IsTag(MachineChemFinisher.SELECTED_CHEM_ID_TAG));
    }

    [Theory]
    [InlineData("AddLegacyButtons", typeof(DebugPanel), nameof(DebugPanel.AddProceduralDebugFunction))]
    [InlineData("AddModernButtons", typeof(CustomUIDebugPanel), "RegisterFunctions")]
    public void ButtonsAppendAfterTheActualNativePopulationMethods(string hook, Type target, string methodName)
    {
        var method = AccessTools.DeclaredMethod(typeof(ItemWarningPreset), hook);
        Assert.NotNull(method.GetCustomAttribute<HarmonyPostfix>());
        var patch = method.GetCustomAttribute<HarmonyPatch>()!;
        Assert.Equal(target, patch.info.declaringType);
        Assert.Equal(methodName, patch.info.methodName);
        Assert.NotNull(AccessTools.DeclaredMethod(target, methodName));
    }

    [Fact]
    public void ModernActionsWaitForNativeEntriesThenAppendWithBluePrefixWithoutDuplicates()
    {
        var entries = (IList)AccessTools.Field(typeof(CustomUIDebugPanel), "entries").GetValue(null)!;
        var registered = AccessTools.Field(typeof(CustomUIDebugPanel), "registered");
        var previous = registered.GetValue(null);
        string nativeSource = "tuck-test-native";
        var manifest = new ModManifest { ID = "tuck-preset-test", Name = "Tuck" };
        int before = entries.Count;
        try
        {
            registered.SetValue(null, false);
            Register(manifest);
            Assert.Equal(before, entries.Count);
            CustomUIDebugPanel.Add(CustomUIDebugPanel.CATEGORY_SPAWN, "Native preset", () => { }, source: nativeSource);
            CustomUIDebugPanel.Add(CustomUIDebugPanel.CATEGORY_MARKETING_CUSTOMERS, "Native customer", () => { }, source: nativeSource);
            registered.SetValue(null, true);
            var hook = AccessTools.DeclaredMethod(typeof(ItemWarningPreset), "AddModernButtons");
            hook.Invoke(null, null);
            hook.Invoke(null, null);
            Register(manifest);
            Assert.Equal(before + 5, entries.Count);
            var ours = entries.Cast<object>().Skip(before + 2).ToArray();
            Assert.Equal(new[] { ButtonName, AppraisalButtonName, InspectionButtonName }.Select(n => Options.FormatMenuLabel(manifest, n)),
                ours.Select(e => Entry<string>(e, "name")));
            Assert.Equal(new[] { "Spawn", "Customers", "Customers" }, ours.Select(e => Entry<string>(e, "category")));
            Assert.Equal(new[] { "Spawn", "CallAppraisalCustomer", "CallSecurityInspection" }, ours.Select(e => Entry<Action>(e, "action").Method.Name));
            Assert.All(ours, e => Assert.Contains("[Tuck]</color> ", Entry<string>(e, "name")));
            Unregister();
            hook.Invoke(null, null);
            Assert.Equal(before + 2, entries.Count);
            Register(manifest); // Re-enable after the native menu already exists.
            Assert.Equal(before + 5, entries.Count);
        }
        finally
        {
            Unregister();
            CustomUIDebugPanel.Remove(nativeSource);
            registered.SetValue(null, previous);
        }
    }

    [Fact]
    public void CustomerActionsUseNativeFactoriesAndArrivalWithoutDismissingVisitors()
    {
        using var module = DseCecil.ModuleDefinition.ReadModule(typeof(ItemWarningPreset).Assembly.Location);
        var type = module.Types.Single(t => t.FullName == typeof(ItemWarningPreset).FullName);
        string[] Calls(string method) => type.Methods.Single(m => m.Name == method).Body.Instructions
            .Select(i => i.Operand).OfType<DseCecil.MethodReference>().Select(m => m.DeclaringType.Name + "." + m.Name).ToArray();
        Assert.Contains("StoreClientListAppraisal.CreateAppraisalRandom", Calls("CallAppraisalCustomer"));
        Assert.Contains("StoreClientList.CreateTrailerInspectionClient", Calls("CallSecurityInspection"));
        var calls = Calls("CallCustomer");
        Assert.Contains("StoreClientManager.AddNextClient", calls);
        Assert.Contains("PlayerStore.TryCallNextClient", calls);
        Assert.DoesNotContain(calls, c => c.Contains("Dismiss") || c.Contains("RingBell"));
    }

    private static T Entry<T>(object entry, string field) => (T)AccessTools.Field(entry.GetType(), field).GetValue(entry)!;

    private sealed class Item(string id) : GameItem(id)
    {
        public override void Validate() { }
        public override void Destroy() => throw new InvalidOperationException("Preset configuration must not destroy items.");
    }
}
