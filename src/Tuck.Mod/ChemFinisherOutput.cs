using System;

namespace Tuck.Mod;

/// <summary>Checks the whole yield against the live tray before invoking the game's press button.</summary>
internal sealed class ChemFinisherOutput : GameItem
{
    private const string Gunpowder = ReloadDirectory.GUN_POWDER_ID;
    private const string MedicalAtlas = "Items/items_medical";

    // Item factories can consume random numbers and allocate item IDs. Use only their sprite geometry.
    internal static (string Atlas, string Sprite)? SpriteFor(string? id) => id switch
    {
        "dream_dust" or "nightmare_dust" => (MedicalAtlas, id),
        "caffeine_pill" => (MedicalAtlas, "cafeine_pill"),
        "zyanide_pill" => (MedicalAtlas, "items_medical_12"),
        "birth_control_pill" => (MedicalAtlas, "items_medical_15"),
        "fanta_pill" => (MedicalAtlas, "oxycodone_pill"),
        "pink_alt_injector" => (MedicalAtlas, "injector_pink_alt"),
        Gunpowder => (AmmoPressHelper.SPRITE_ATLAS, Gunpowder),
        _ => null
    };

    internal static ChemFinisherOutput? Create(string? id)
    {
        if (id == null || SpriteFor(id) is not { } sprite || !DirectoryMaster.Has<GameItem>(id)
            || RenderHandler.TryLoadFromAtlas(sprite.Atlas, sprite.Sprite) == null) return null;
        return new ChemFinisherOutput(id, BuildShapeFromSprite(sprite.Atlas, sprite.Sprite));
    }

    internal ChemFinisherOutput(string id, GridShape productShape) : base(id)
    {
        shape = productShape;
        modifiedShape = shape.Clone();
        state.EnableTag("IS_OWNED_TAG");
        modifiedState = state.Clone();
    }

    internal bool CanPress(GameItem machine, GameSlotInventory input, GameGridInventory tray)
    {
        if (machine.ReadTagString(MachineChemFinisher.SELECTED_CHEM_ID_TAG) != identifier
            || !MachineChemFinisher.CanOutput(machine, input)) return false;

        // CanOutput checks the unprocessed mix. PressUses computes the yield after processing loss.
        var recipe = ChemFinisherRecipe.GetRecipeById(identifier);
        int uses = recipe.usesFromPurity == null ? 1
            : recipe.usesFromPurity(recipe.GetPressPurity(input.childItem, MachineChemFinisher.GetLoss(machine)));
        return Fits(tray, uses);
    }

    internal bool TryPress(GameItem machine, GameSlotInventory input, GameGridInventory tray, MachineryButton original)
    {
        if (!CanPress(machine, input, tray)) return false;
        // The game's button owns all chemistry and placement. Count only presses that consumed mix.
        var mix = input.childItem;
        int before = WaterHelper.GetTotalVolume(mix);
        return original.Select() && WaterHelper.GetTotalVolume(mix) < before;
    }

    internal bool Fits(GameGridInventory tray, int uses)
    {
        if (uses <= 0) return false;
        if (identifier == Gunpowder)
        {
            // AddUsesToGrid fills owned packs first. Order cannot change the total room.
            foreach (var pack in tray.childItems)
            {
                if (!pack.IsID(identifier) || !GeneralHelper.IsItemOwned(pack)) continue;
                int free = pack.ReadTagInt(UseCountHelper.MAX_USE_COUNT_INT) - AmmoPressHelper.GetUsesLeft(pack);
                if (free > 0) uses -= free;
                if (uses <= 0) return true;
            }
            // Even a lab-pure press makes at most one new pack.
            if (uses > AmmoPressHelper.GUN_POWDER_USES) return false;
        }

        // TryFindOneValidInventorySlot sorts the live tray and searches nested containers.
        // Ask only about direct placements, including the tray's locks and admission rules.
        var candidate = new GridShapeBuilder(shape);
        for (int flip = 0; flip < 2; flip++)
        for (int rotation = 0; rotation < 4; rotation++)
        for (int y = 0; y < tray.inventoryShape.height; y++)
        for (int x = 0; x < tray.inventoryShape.width; x++)
        {
            candidate.SetTransform(x, y, flip != 0, rotation);
            if (tray.TryInventorySlot(this, 1, candidate).numTransfer > 0) return true;
        }
        return false;
    }

    public override void Validate() { }
    public override void Destroy() => throw new InvalidOperationException("A finisher preview cannot be consumed.");
}
