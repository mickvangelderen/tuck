using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace Tuck.Mod.Tests;

[Collection("Game config")]
public class ChemFinisherSettingsTests : IDisposable
{
    private readonly string _modId = "tuck-chem-test-" + Guid.NewGuid().ToString("N");
    private readonly ModConfig _config;
    private readonly Options _options;
    private readonly ConfigEntry<bool> _entry;
    private static Dictionary<string, ModConfig> Configs =>
        (Dictionary<string, ModConfig>)typeof(ModConfig).GetField("configs", BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null)!;

    public ChemFinisherSettingsTests()
    {
        _config = (ModConfig)Activator.CreateInstance(typeof(ModConfig), BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, args: [_modId], culture: null)!;
        Configs.Add(_modId, _config);
        _options = new Options(new ModManifest { ID = _modId, Name = "Tuck" });
        _entry = (ConfigEntry<bool>)_config.Get("chem_finisher_batches");
        _options.ChemFinisherBatches.Register();
    }

    [Fact]
    public void DisabledAtStartupDoesNotTouchTheMachineOrInstallControls()
    {
        Set(false);
        Assert.False(_options.ChemFinisherBatches.Value);
        ChemFinisherBatch.Register(_options);
        Assert.False(ChemFinisherBatch.IsEnabled);
        // A null sentinel would fail if the postfix tried to inspect any machine UI while disabled.
        ChemFinisherBatch.Postfix(null!);
    }

    [Fact]
    public void GameplayAndModsSettingsUseTheSameLiveToggle()
    {
        Assert.True(_entry.Default);
        Assert.False(_entry.RequiresRestart);
        ChemFinisherBatch.Register(_options);
        Assert.True(ChemFinisherBatch.IsEnabled);
        var row = GameOptionRegistry.Find(ModHelper.GameOptionId(_modId, _entry.Key));
        Assert.Equal(GameOptionRegistry.Kind.Toggle, row.kind);
        Assert.True(row.getBool());
        Assert.True(_options.ChemFinisherBatches.Value);

        WithoutSaving(() => row.setBool(false));
        Assert.False(_options.ChemFinisherBatches.Value);
        Assert.False(ChemFinisherBatch.IsEnabled);
        ChemFinisherBatch.Postfix(null!);

        WithoutSaving(() => row.setBool(true));
        Assert.True(_options.ChemFinisherBatches.Value);
        Assert.True(ChemFinisherBatch.IsEnabled);
        WithoutSaving(() => row.setBool(false));

        Set(true); // The Mods settings UI writes the config entry directly.
        Assert.True(row.getBool());
        Assert.True(ChemFinisherBatch.IsEnabled);
        Set(false);
        Assert.False(ChemFinisherBatch.IsEnabled);
        ChemFinisherBatch.Postfix(null!);
    }

    [Fact]
    public void UnregisterRemovesTheSettingListenerAndCannotReenableTheFeature()
    {
        ChemFinisherBatch.Register(_options);
        var changedField = typeof(ConfigEntry<bool>).GetField("OnChanged", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.Single(((Delegate)changedField.GetValue(_entry)!).GetInvocationList());
        ChemFinisherBatch.Unregister();
        Assert.Null(changedField.GetValue(_entry));
        Set(false);
        Set(true);
        Assert.False(ChemFinisherBatch.IsEnabled);
        ChemFinisherBatch.Postfix(null!);
    }

    [Fact]
    public void FinisherControlsLeaveTheGamesPeriodicStatusAndTranslationsAlone()
    {
        using var module = DseCecil.ModuleDefinition.ReadModule(typeof(ChemFinisherControls).Assembly.Location);
        var controls = module.GetType(typeof(ChemFinisherControls).FullName);
        var references = controls.NestedTypes.Append(controls).SelectMany(t => t.Methods)
            .SelectMany(m => m.Body.Instructions).Select(i => i.Operand).OfType<DseCecil.MemberReference>().ToList();
        Assert.DoesNotContain(references, r => r.Name == nameof(GameItem.onOneSecondItemFunc));
        Assert.DoesNotContain(references, r => r.DeclaringType?.Name == nameof(LocHelper));
        Assert.DoesNotContain(AccessTools.Method(typeof(ChemFinisherControls), "Install").GetParameters(),
            p => p.ParameterType == typeof(MachineryText));
    }

    [Fact]
    public void OnlyTheConfirmationButtonCancelsBatchesBeforeTheFade()
    {
        var patches = AccessTools.GetDeclaredMethods(typeof(ChemFinisherBatch))
            .Where(m => m.GetCustomAttribute<HarmonyPatch>()?.info.declaringType == typeof(EndOfDayUIManager));
        var confirmation = Assert.Single(patches);
        Assert.True(confirmation.IsDefined(typeof(HarmonyPrefix)));
        Assert.Equal(nameof(EndOfDayUIManager.OnEndDayButtonClick), confirmation.GetCustomAttribute<HarmonyPatch>()!.info.methodName);
        Assert.Equal(nameof(ChemFinisherBatch.CancelBeforeSleep), confirmation.Name);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SleepConfirmationDiscardsEveryPendingBatchOnlyWhileEnabled(bool enabled)
    {
        Set(enabled);
        ChemFinisherBatch.Register(_options);
        double now = 0;
        int products = 0;
        var queues = Enumerable.Range(0, 2).Select(_ =>
            new ChemPrintQueue(() => now, () => { products++; return true; })).ToArray();
        var controls = (List<ChemFinisherControls>)AccessTools.Field(typeof(ChemFinisherBatch), "Controls").GetValue(null)!;
        int first = controls.Count;
        try
        {
            foreach (var queue in queues)
            {
                controls.Add(ControlsFor(queue));
                queue.Enqueue(20);
                Assert.True(queue.Tick());
            }
            ChemFinisherBatch.CancelBeforeSleep();
            now = 0.1; // During the fade.
            Assert.All(queues, q => Assert.Equal(!enabled, q.Tick()));
            now = 360; // Waking cannot revive cancelled work.
            Assert.All(queues, q => Assert.Equal(!enabled, q.Tick()));
            Assert.Equal(enabled ? 2 : 6, products);
            if (!enabled) return;
            queues[0].Enqueue(1);
            Assert.True(queues[0].Tick());
            Assert.Equal(3, products);
            Assert.Equal(1, queues[0].Total);
        }
        finally { controls.RemoveRange(first, controls.Count - first); }
    }

    [Fact]
    public void ClosingAndReopeningTheWindowDiscardsWorkAndClearsProgressOnce()
    {
        double now = 0;
        int prints = 0;
        var queue = new ChemPrintQueue(() => now, () => { prints++; return true; });
        var controls = ControlsFor(queue);
        var changes = new List<ChemPrintQueue.PrintState>();
        queue.ProgressChanged += q => changes.Add(q.State);
        queue.Enqueue(5);
        queue.Tick();
        AccessTools.Method(typeof(ChemFinisherControls), "OnDisable").Invoke(controls, null);
        controls.Cancel();
        Assert.Equal([ChemPrintQueue.PrintState.Printing, ChemPrintQueue.PrintState.Printing,
            ChemPrintQueue.PrintState.Ready], changes);
        Assert.Equal((0L, 0L), (queue.Completed, queue.Total));
        AccessTools.Method(typeof(ChemFinisherControls), "OnEnable").Invoke(controls, null);
        now = 1;
        Assert.False(queue.Tick());
        Assert.Equal(1, prints);
    }

    private static ChemFinisherControls ControlsFor(ChemPrintQueue queue)
    {
        var controls = (ChemFinisherControls)RuntimeHelpers.GetUninitializedObject(typeof(ChemFinisherControls));
        AccessTools.Field(typeof(ChemFinisherControls), "_queue").SetValue(controls, queue);
        return controls;
    }

    private void Set(bool value) => WithoutSaving(() => _entry.Set(value));

    private void WithoutSaving(Action change)
    {
        var property = typeof(ConfigEntry).GetProperty(nameof(ConfigEntry.Config))!;
        property.SetValue(_entry, null);
        try { change(); }
        finally { property.SetValue(_entry, _config); }
    }

    public void Dispose()
    {
        ChemFinisherBatch.Unregister();
        _options.ChemFinisherBatches.Unregister();
        Configs.Remove(_modId);
    }
}
