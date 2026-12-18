using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using DseCecil.Cil;

namespace Tuck.Mod.Tests;

[Collection("Game config")]
public class ChemFinisherOutputTests : IDisposable
{
    private const string Powder = "gun_powder";
    private readonly UISettings _previous = UISettings.current;

    public ChemFinisherOutputTests()
    {
        UISettings.current = Raw<UISettings>();
        UISettings.current.gridSize = 16;
    }

    public void Dispose() => UISettings.current = _previous;

    [Theory]
    [InlineData(15, true, true)]
    [InlineData(25, true, false)]
    [InlineData(15, false, false)]
    [InlineData(25, false, false)]
    public void OnlyOwnedPacksCanAbsorbTheWholeYieldInAFullTray(int uses, bool owned, bool fits)
    {
        var pack = Pack(0, 45, owned);
        var product = new ChemFinisherOutput(Powder, Shape(1, 1));
        Assert.Equal(fits, product.Fits(Grid(1, 1, pack), uses));
        Assert.True(product.Fits(Grid(2, 1, pack), uses));
        Assert.Equal(45, AmmoPressHelper.GetUsesLeft(pack));
        Assert.Null(product.parentInventory);
    }

    [Fact]
    public void SpareUsesAcrossPacksAreCountedWithoutRefillingOrSortingTheTray()
    {
        var right = Pack(2, 50);
        var middle = Pack(1, 45);
        var left = Pack(0, 1);
        left.identifier = "primer";
        var tray = Grid(3, 1, right, middle, left);
        var product = new ChemFinisherOutput(Powder, Shape(1, 1));
        Assert.True(product.Fits(tray, 25));
        Assert.False(product.Fits(tray, 35));
        Assert.Equal(new GameItem[] { right, middle, left }, tray.childItems);
        Assert.Equal(new[] { 50, 45, 1 }, tray.childItems.Select(AmmoPressHelper.GetUsesLeft));
    }

    [Fact]
    public void ANewProductMustFitItsShapeAndPassTrayRules()
    {
        var product = new ChemFinisherOutput("pink_alt_injector", Shape(1, 3));
        var tray = Grid(3, 1);
        Assert.True(product.Fits(tray, 1)); // Rotation required.
        var middle = new Item("block") { modifiedShape = Shape(1, 2).SetPosition(1, 0) };
        Assert.False(product.Fits(Grid(3, 2, middle), 1)); // Four free cells, no length-three opening.
        tray.LockInv();
        Assert.False(product.Fits(tray, 1));
        tray.UnlockInv();
        tray.mayInventoryAddItemFunc = (_, _) => false;
        Assert.False(product.Fits(tray, 1));
        tray.mayInventoryAddItemFunc = ContainerHelper.CanContainerStoredItem;
        tray.maxSlotAddItemFunc = (_, _, _) => 0;
        Assert.False(product.Fits(tray, 1));
        Assert.Empty(tray.childItems);
    }

    [Theory]
    [InlineData("dream_dust", "DreamDust")]
    [InlineData("nightmare_dust", "NightmareDust")]
    [InlineData("caffeine_pill", "CaffeinePill")]
    [InlineData("zyanide_pill", "ZyanidePill")]
    [InlineData("birth_control_pill", "BirthControlPill")]
    [InlineData("fanta_pill", "FentanylPill")]
    [InlineData("pink_alt_injector", "Injector")]
    [InlineData(Powder, "GunPowder")]
    public void PreviewUsesTheProductFactorySprite(string id, string factory)
    {
        using var game = DseCecil.ModuleDefinition.ReadModule(typeof(GameItem).Assembly.Location);
        var directory = game.GetType(id == Powder ? "ReloadDirectory" : "MedsItemDirectory");
        var method = directory.Methods.Single(m => m.Name == factory);
        var strings = method.Body.Instructions.Select(i => i.Operand).OfType<string>().ToArray();
        var sprite = ChemFinisherOutput.SpriteFor(id);
        Assert.NotNull(sprite);
        Assert.Contains(sprite.Value.Atlas, strings);
        Assert.Contains(sprite.Value.Sprite, strings);
    }

    [Fact]
    public void UnknownOrMissingRecipesHaveNoPreview()
    {
        Assert.Null(ChemFinisherOutput.Create(null));
        Assert.Null(ChemFinisherOutput.Create("modded_product"));
    }

    [Fact]
    public void PressesMatchTheGame()
    {
        // The game's recipe and liquid catalogs need Unity localization at initialization.
        // Load a private in-memory copy with just the display names stubbed.
        using var game = DseCecil.ModuleDefinition.ReadModule(typeof(GameItem).Assembly.Location);
        foreach (var method in game.GetType(nameof(LocHelper)).Methods.Where(m =>
            m.Name is "GetLocalizedItem" or "GetLocalizedMechanic" or "GetLocalizedOrDefault" or "GetLocalizedMechanicOrDefault"))
        {
            method.Body = new DseCecil.Cil.MethodBody(method);
            method.Body.Instructions.Add(Instruction.Create(OpCodes.Ldstr, ""));
            method.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        }
        using var image = new MemoryStream();
        game.Write(image);
        image.Position = 0;
        var context = new AssemblyLoadContext("Finisher", isCollectible: true);
        try
        {
            context.LoadFromStream(image);
            context.LoadFromAssemblyPath(typeof(ChemFinisherOutput).Assembly.Location);
            var tests = context.LoadFromAssemblyPath(GetType().Assembly.Location);
            tests.GetType(GetType().FullName!)!.GetMethod(nameof(CheckPresses), BindingFlags.NonPublic | BindingFlags.Static)!
                .CreateDelegate<Action>()();
        }
        finally { context.Unload(); }
    }

    private static void CheckPresses()
    {
        using var settings = new ChemFinisherOutputTests();
        var directory = Raw<ReloadDirectory>();
        typeof(Directory<GameItem>).GetProperty(nameof(directory.factoryDictionary))!
            .SetValue(directory, new Dictionary<string, Func<GameItem>> { [Powder] = () => Pack(0, 60) });
        DirectoryMaster.AddDirectory(directory);
        CheckMix();
        CheckReadiness();
        CheckOriginalProducts();
        CheckFailedPress();
        foreach (var (request, supply, capacity, expected) in new[]
            { (1, 1, 1, 1), (5, 5, 3, 5), (20, 20, 9, 20), (5, 5, 1, 2), (5, 2, 3, 2) })
        {
            var (machine, input, mix) = Setup(supply * 35000, supply * 15000);
            var tray = Grid(capacity, 1);
            var product = new ChemFinisherOutput(Powder, Shape(1, 1));
            var recipe = ChemFinisherRecipe.GetRecipeById(Powder);
            var press = Raw<MachineryButton>().SetCallback(() => MachineChemFinisher.PressUses(machine, mix, tray, recipe));
            double time = 0;
            var queue = new ChemPrintQueue(() => time, () => product.TryPress(machine, input, tray, press));
            queue.Enqueue(request);
            for (int i = 0; i <= request; i++)
            {
                queue.Tick();
                time += 0.02;
            }
            var (_, _, manualMix) = Setup(supply * 35000, supply * 15000);
            var manualTray = Grid(capacity, 1);
            for (int i = 0; i < expected; i++)
                MachineChemFinisher.PressUses(machine, manualMix, manualTray, recipe);
            Assert.Equal(expected, queue.Completed);
            Assert.Equal(ChemPrintQueue.PrintState.Ready, queue.State);
            Assert.Equal((supply - expected) * 50000, WaterHelper.GetTotalVolume(mix));
            Assert.Equal(WaterHelper.GetLiquidParts(manualMix), WaterHelper.GetLiquidParts(mix));
            Assert.Equal(expected * 25, tray.childItems.Sum(AmmoPressHelper.GetUsesLeft));
            Assert.Equal(manualTray.childItems.Select(AmmoPressHelper.GetUsesLeft), tray.childItems.Select(AmmoPressHelper.GetUsesLeft));
            Assert.Null(product.parentInventory);
        }
    }

    private static void CheckReadiness()
    {
        var (machine, input, mix) = Setup(35000, 15000);
        var tray = Grid(1, 1, Pack(0, 60));
        var product = new ChemFinisherOutput(Powder, Shape(1, 1));
        Assert.True(MachineChemFinisher.CanOutput(machine, input));
        Assert.False(product.CanPress(machine, input, tray));
        MissingIngredients.Items(tray).Clear();
        Assert.True(product.CanPress(machine, input, tray));
        var slot = typeof(GameSlotInventory).GetField("currentItem", BindingFlags.NonPublic | BindingFlags.Instance)!;
        slot.SetValue(input, null);
        Assert.False(product.CanPress(machine, input, tray));
        slot.SetValue(input, mix);
        Assert.True(product.CanPress(machine, input, tray));
    }

    private static void CheckFailedPress()
    {
        var (machine, input, mix) = Setup(35000, 15000);
        var tray = Grid(1, 1);
        var product = new ChemFinisherOutput(Powder, Shape(1, 1));
        var press = Raw<MachineryButton>().SetCallback(() => { });
        Assert.False(product.TryPress(machine, input, tray, press));
        var failure = new InvalidOperationException("Original action failed");
        press.SetCallback(() => throw failure);
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => product.TryPress(machine, input, tray, press)));
        Assert.Equal(50000, WaterHelper.GetTotalVolume(mix));
        machine.modifiedState.GetTag(MachineChemFinisher.SELECTED_CHEM_ID_TAG).SetString("dream_dust");
        Assert.False(product.CanPress(machine, input, tray));
    }

    private static void CheckOriginalProducts()
    {
        foreach (var recipe in ChemFinisherRecipe.chemFinisherRecipes)
        {
            Assert.NotNull(ChemFinisherOutput.SpriteFor(recipe.identifier));
            if (recipe.identifier == Powder) continue;
            var (machine, input, mix) = Setup(0, recipe.requiredVolume);
            machine.modifiedState.GetTag(MachineChemFinisher.SELECTED_CHEM_ID_TAG).SetString(recipe.identifier);
            var product = new ChemFinisherOutput(recipe.identifier, Shape(1, 1));
            var tray = Grid(1, 1);
            var press = Raw<MachineryButton>().SetCallback(() =>
            {
                WaterHelper.RemoveAndReturn(mix, recipe.requiredVolume);
                var fresh = new Item(recipe.identifier) { modifiedShape = Shape(1, 1) };
                fresh.modifiedState.EnableTag("IS_OWNED_TAG");
                Assert.Equal(0, GraphUtils.TryAcceptAll(tray, fresh));
            });
            Assert.False(product.TryPress(machine, input, Grid(1, 1, Pack(0, 1)), press));
            Assert.True(product.TryPress(machine, input, tray, press));
            Assert.NotSame(product, Assert.Single(tray.childItems));
            Assert.False(product.CanPress(machine, input, Grid(1, 1)));
        }
    }

    private static void CheckMix()
    {
        var product = new ChemFinisherOutput(Powder, Shape(1, 1));
        foreach (var (powder, filler, wet, uses, fits) in new[]
        {
            (22500, 27500, 0, 50, true), // At 45% before loss. Only 10 uses after 12% loss.
            (22499, 27501, 0, 50, false),
            (35000, 14999, 0, 0, false),
            (35000, 15000, 101, 0, false),
            (30000, 20000, 0, 45, true),
            (35000, 15000, 0, 45, false)
        })
        {
            var (machine, input, mix) = Setup(powder, filler);
            mix.Set(Liquid.GetCurrentPartFromId("water"), wet);
            var tray = Grid(1, 1, Pack(0, uses));
            var before = WaterHelper.GetLiquidParts(mix);
            Assert.Equal(fits, product.CanPress(machine, input, tray));
            Assert.Equal(before, WaterHelper.GetLiquidParts(mix));
            Assert.Equal(uses, AmmoPressHelper.GetUsesLeft(Assert.Single(tray.childItems)));
        }
    }

    private static (Item Machine, GameSlotInventory Input, Item Mix) Setup(int powder, int filler)
    {
        var machine = new Item("chem_finisher");
        machine.modifiedState.GetTag(MachineChemFinisher.SELECTED_CHEM_ID_TAG).Enable().SetString(Powder);
        var input = Raw<GameSlotInventory>();
        var mix = new Item("mix");
        mix.EnableTag(WaterHelper.LIQUID_CONTAINER_TAG);
        mix.EnableTag("WINE_CONTAINER_TAG"); // Skip the sprite update.
        typeof(GameSlotInventory).GetField("currentItem", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(input, mix);
        mix.Set(Liquid.GetCurrentPartFromId("black_powder"), powder);
        mix.Set(Liquid.GetCurrentPartFromId("starch"), filler);
        return (machine, input, mix);
    }

    private static GridShapeBuilder Shape(int width, int height) => new GridShapeBuilder(width, height).SetDataFill(1);

    private static T Raw<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

    private static GameGridInventory Grid(int width, int height, params Item[] items)
    {
        var grid = Raw<Tray>();
        typeof(GameGridInventory).GetProperty(nameof(GameGridInventory.inventoryShape))!
            .SetValue(grid, new GridShapeBuilder(width, height).SetDataOutside(1));
        typeof(GameGridInventory).GetField("items", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(grid, items.Cast<GameItem>().ToList());
        grid.mayInventoryAddItemFunc = ContainerHelper.CanContainerStoredItem;
        return grid;
    }

    private static Item Pack(int x, int uses, bool owned = true)
    {
        var pack = new Item(Powder) { uniqueId = 1, shape = Shape(1, 1), modifiedShape = Shape(1, 1).SetPosition(x, 0) };
        if (owned) pack.EnableTag("IS_OWNED_TAG");
        pack.EnableTag("USE_COUNT_ITEM_TAG");
        pack.Set(UseCountHelper.MAX_USE_COUNT_INT, 60);
        pack.Set(UseCountHelper.CURRENT_USE_COUNT_INT, uses);
        return pack;
    }

    // Keep the game's admission and slot search. Skip rendering after the chosen slot is committed.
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

    private sealed class Item(string id) : GameItem(id)
    {
        internal void Set(string tag, int value) => ModifyTag(tag, t => t.Enable().SetInt(value));
        public override void Validate() { }
        public override void Destroy() => throw new InvalidOperationException();
    }
}
