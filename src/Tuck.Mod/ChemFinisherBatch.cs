using System.Collections.Generic;
using HarmonyLib;

namespace Tuck.Mod;

internal static class ChemFinisherBatch
{
    private static Options? _options;
    private static readonly List<ChemFinisherControls> Controls = new();

    internal static bool IsEnabled => _options?.ChemFinisherBatches.Value == true;

    public static void Register(Options options)
    {
        _options = options;
        options.ChemFinisherBatches.OnChanged += OnChanged;
        OnChanged(options.ChemFinisherBatches.Value);
    }

    public static void Unregister()
    {
        if (_options != null) _options.ChemFinisherBatches.OnChanged -= OnChanged;
        _options = null;
        RemoveControls();
    }

    private static void OnChanged(bool enabled)
    {
        if (!enabled)
        {
            RemoveControls();
            return;
        }
        // Re-enable existing machines as well as newly constructed ones, without a restart.
        if (EmporiumEntry.Instance == null) return;
        foreach (var item in EmporiumEntry.Instance.GetAllItems())
            if (item.identifier == "chem_finisher") Install(item);
    }

    private static void RemoveControls()
    {
        foreach (var controls in Controls.ToArray())
            if (controls != null) controls.Uninstall();
        Controls.Clear();
    }

    internal static void Forget(ChemFinisherControls controls) => Controls.Remove(controls);

    // EndNight runs after the fade. Discard pending work as soon as sleep is confirmed.
    [HarmonyPrefix, HarmonyPatch(typeof(EndOfDayUIManager), nameof(EndOfDayUIManager.OnEndDayButtonClick))]
    internal static void CancelBeforeSleep()
    {
        if (!IsEnabled) return;
        foreach (var controls in Controls) controls.Cancel();
    }

    [HarmonyPostfix, HarmonyPatch(typeof(MachineChemFinisher), nameof(MachineChemFinisher.ChemFinisher))]
    internal static void Postfix(GameItem __result)
    {
        if (!IsEnabled) return;
        Install(__result);
    }

    private static void Install(GameItem machine)
    {
        if (machine.contentWindow?.childElement is not MachineryPanelRow panels
            || MachineHelper.GetBodyStorage(machine, 1) is not GameSlotInventory input
            || MachineHelper.GetBodyStorage(machine, 2) is not GameGridInventory output) return;

        foreach (var panel in panels.Panels)
        {
            if (panel.role != "control" || panel.content is not MachineryStack stack
                || stack.elements.Count != 4 || stack.elements[3] is not MachineryButton original
                || original.isHidden) continue;
            Controls.Add(ChemFinisherControls.Install(machine, input, output, stack, original, _options!));
            break;
        }
    }
}
