using UnityEngine;

namespace Tuck.Mod;

internal sealed class ChemFinisherControls : MonoBehaviour
{
    private GameItem _machine = null!;
    private GameSlotInventory _input = null!;
    private GameGridInventory _output = null!;
    private MachineryStack _stack = null!;
    private MachineryButton _original = null!;
    private ChemPrintQueue _queue = null!;
    private MachineryStack _batch = null!;
    private MachineryButton[] _buttons = null!;
    private ChemFinisherOutput? _product;
    private string? _recipe;
    private float _nextRefresh;

    internal static ChemFinisherControls Install(GameItem machine, GameSlotInventory input,
        GameGridInventory output, MachineryStack stack, MachineryButton original, Options options)
    {
        var controls = machine.contentWindow.handler.gameObject.AddComponent<ChemFinisherControls>();
        controls._machine = machine;
        controls._input = input;
        controls._output = output;
        controls._stack = stack;
        controls._original = original;
        controls._queue = new ChemPrintQueue(() => Time.realtimeSinceStartupAsDouble, controls.TryPrintOne);
        controls._buttons = new MachineryButton[3];
        int[] counts = { 1, 5, 20 };
        for (int i = 0; i < counts.Length; i++)
        {
            int count = counts[i];
            controls._buttons[i] = new MachineryButton(count.ToString(), () => controls.Enqueue(count), width: 22);
        }
        // Reserve a line under the buttons so a new batch doesn't move them under the cursor.
        var progress = new MachineryText("", uppercase: false);
        controls._queue.ProgressChanged += queue => progress.SetText(ProgressText(options, queue));
        controls._batch = MachineryStack.Vertical(MachineryStack.Horizontal(controls._buttons), progress);
        stack.Add(controls._batch);
        controls.Refresh();
        return controls;
    }

    private void Update()
    {
        // Refresh a changed recipe before executing any queued work, including after reopening the window.
        if (_recipe != SelectedRecipe() || Time.unscaledTime >= _nextRefresh)
        {
            _nextRefresh = Time.unscaledTime + 0.2f;
            Refresh();
        }
        if (!Interactable.isPaused && Time.timeScale > 0f && _queue.Tick()) Refresh();
    }

    internal static string ProgressText(Options options, ChemPrintQueue queue) =>
        queue.State == ChemPrintQueue.PrintState.Printing
            ? options.Text("printing_x_of_y", queue.Completed, queue.Total) : "";

    internal void Cancel() => _queue.Cancel();
    private void OnDisable() => Cancel();
    private void OnEnable() => _nextRefresh = 0f;

    private string? SelectedRecipe() => _machine.IsTag(MachineChemFinisher.SELECTED_CHEM_ID_TAG)
        ? _machine.GetTagReadonly(MachineChemFinisher.SELECTED_CHEM_ID_TAG).GetString() : null;

    private bool Refresh()
    {
        string? recipe = SelectedRecipe();
        if (recipe != _recipe)
        {
            Cancel();
            _recipe = recipe;
            _product = ChemFinisherOutput.Create(recipe);
        }
        // Leave the game's button available when a recipe has no known output geometry.
        bool visible = _product != null;
        _original.SetHidden(recipe == null || visible);
        if (_batch.handler.gameObject.activeSelf != visible)
        {
            _batch.handler.gameObject.SetActive(visible);
            _stack.Validate();
            _machine.contentWindow.Validate();
        }
        bool ready = CanUseButton && _product?.CanPress(_machine, _input, _output) == true;
        foreach (var button in _buttons) button.SetDisabled(!ready);
        return ready;
    }

    private bool CanUseButton => ChemFinisherBatch.IsEnabled && enabled && !_original.isDisabled;

    private void Enqueue(int count)
    {
        if (!CanUseButton || !Refresh()) return;
        _queue.Enqueue(count);
    }

    private bool TryPrintOne() => CanUseButton && _product?.TryPress(_machine, _input, _output, _original) == true;

    internal void Uninstall()
    {
        Cancel();
        enabled = false;
        _batch.handler.gameObject.SetActive(false);
        _stack.Detach(_batch);
        Destroy(_batch.handler.gameObject);
        _original.Show();
        _machine.contentWindow.Validate();
        ChemFinisherBatch.Forget(this);
        Destroy(this);
    }

    private void OnDestroy()
    {
        ChemFinisherBatch.Forget(this);
    }
}
