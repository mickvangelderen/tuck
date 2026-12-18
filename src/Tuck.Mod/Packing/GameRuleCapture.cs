using System;
using System.Collections.Generic;
using System.Linq;
using global::Tuck.PackSolver;

namespace Tuck.Mod.Packing;

/// <summary>Known vanilla rules for speculative planning; execution checks live transfer callbacks.</summary>
internal static class GameRuleCapture
{
    // ContainerItemDirectory and ShipSystemDirectory: ordinary InitBackpackItem/InitContainerItem grids.
    private static readonly HashSet<string> OrdinaryContainers = new(StringComparer.Ordinal)
    {
        "fanny_pack", "satchel", "kids_backpack", "kids_backpack_large", "backpack_small", "backpack_medium",
        "backpack_medium_military", "backpack_large", "backpack_large_military",
        "makeshift_storage_bay", "storage_bay", "storage_bay_large"
    };
    internal static readonly string[] Tags =
    {
        "IS_OWNED_TAG", "PINNED_TAG", "LOCKED_TAG", "MODULE_STUCK_TAG", "DEBRIS_PILE_TAG", "ITEM_BEHIND_LOCK_TAG",
        "BACKPACK_TAG", "CONTAINER_TAG", "NESTABLE_DEVICE_TAG", "STORABLE_PACKAGE_TAG", "HAZARDOUS_WASTE_TAG", "STORAGE",
        "CAN_USE_ON_NON_OWNED_TAG", "TOOLBOX_ITEM_TAG", "LIQUID_CONTAINER_DROPPER_TAG",
        "FIREARM", "GUN_MOD", "AMMUNITION", "GUN_FRAME_TAG", "SECURITY_SUPPLY", "RELOAD_COMPONENT_TAG", "PRECISION_TOOL_TAG",
        "HOPPER_INTAKE_TAG", "HOPPER_OUTLET_TAG",
        "CHEMICAL_SUPPLIES", "LIQUID_CONTAINER_TAG", "NARCOTIC", "MEDICAL",
        "WATER_PURIFICATION_SUPPLY", "CHEMICAL_PRODUCT_TAG", "power_source_item", "armor_item", "ORGAN_ITEM_TAG", "not_purchased"
    };
    internal static readonly string[] IntTags = { "power_source_item_energy", "POWER_SOURCE_ITEM_VALUE_PERCENT_INT",
        "amenities", "amenities_use", "current_armor_value", "current_max_armor_value", "armor_efficiency",
        "LIQUID_CONTAINER_CURRENT", "ORGAN_HEALTH_INT", "ORGAN_HEALTH_MAX_INT", "TOOLBOX_UNLOCKED_SLOTS_INT" };
    internal static readonly string[] Types = { "STORAGE", "MACHINE", "TOOL", "MELEE_WEAPON" };

    internal static ItemDefinition Definition(GameItem item)
    {
        // The game can wrap a custom factory's shape callback in a vanilla delegate.
        // Check both origins without invoking either callback during capture.
        var modifier = item.parentItemShapeModifierForItemFunc;
        var shape = modifier == null ? ParentShapeRule.None
            : item.IsTag(GunModHelper.WEAPON_MOD_TAG) && modifier.Method.Module == typeof(GameItem).Module
                && DirectoryMaster.GetFactory<GameItem>(item.identifier)?.Method.Module == typeof(GameItem).Module
                ? ParentShapeRule.GunAttachment : ParentShapeRule.Unsupported;
        bool state = item.parentItemStateModifierForItemFunc != null;
        string? unsupported = HiddenStashHelper.IsStash(item) ? "The Dumping Ground stash cannot move."
            : state || shape == ParentShapeRule.Unsupported ? "Parent modifier is not represented." : null;
        // Plan existing stacks whole; execution checks the game's current quantity limits.
        return new(item.identifier, new ItemRules(quantity: new(maximum: int.MaxValue), parentShape: shape,
            unsupportedParentState: state, unsupportedTransfer: unsupported));
    }

    internal static (AdmissionRule Rule, string? Unsupported) InventoryRule(GameInventory inventory, GameItem? owner, string id,
        PackRoots roots, bool allowsHazardousWaste, bool sourceOnly = false)
    {
        string? unsupported = null;
        if (inventory.parentItemShapeModifierForItemFunc != null || inventory.parentItemStateModifierForItemFunc != null)
            unsupported = "Inventory parent modifiers are not represented.";
        if (unsupported != null) return (new(AdmissionKind.Unsupported), unsupported);
        if (sourceOnly) return (new(AdmissionKind.SourceOnly), null);
        if (id == roots.Backpack) return (new(AdmissionKind.Backpack), null);
        if (id == roots.Ground) return (new(AdmissionKind.Ground, allowsHazardousWaste: allowsHazardousWaste), null);
        if (id == roots.Left || id == roots.Right) return (new(AdmissionKind.Owned), null);
        if (owner?.identifier == "toolbox" && inventory is GameSlotInventory
            && inventory.identifier != null && inventory.identifier.StartsWith("toolbox_slot_", StringComparison.Ordinal)
            && int.TryParse(inventory.identifier.Substring("toolbox_slot_".Length), out int slot) && slot >= 0 && slot < 9)
            return (new(AdmissionKind.Toolbox, slotIndex: slot), null);
        // Material tools wrap their storage in a machinery panel. Storing items never runs the tool's compaction action.
        if (inventory is GameGridInventory && owner?.IsTag(MaterialCompactorHelper.TOOL_TAG) == true
            && MaterialCompactorHelper.GetGrid(owner) == inventory)
        {
            var materials = owner.identifier switch
            {
                "scrap_compactor" => new[] { "scrap_metal", "compacted_scrap_metal", "junk", "compacted_junk" },
                "parts_organizer" => new[] { "common_electronic", "common_electronic_tray", "nuts_metal", "screw_box" },
                "wire_spooler" => new[] { "wire", "wire_spool", "printer_plastic", "filament_spool" },
                _ => null
            };
            if (materials != null) return (new(AdmissionKind.Container, Array.Empty<string>(), materials), null);
        }
        // Only the content grid is covered; an examine/attachment inventory is a different rule family.
        bool contentGrid = owner?.contentWindow?.child == inventory && inventory is GameGridInventory;
        if (contentGrid && owner!.identifier is "machine_bay" or "machine_bay_ext") return (new(AdmissionKind.MachineBay), null);
        if (contentGrid && OrdinaryContainers.Contains(owner!.identifier)) return (new(AdmissionKind.Container), null);
        if (contentGrid && owner!.identifier == "storage_bay_gun")
        {
            var tags = new List<string> { "FIREARM", "GUN_MOD", "AMMUNITION", "GUN_FRAME_TAG",
                "SECURITY_SUPPLY", "RELOAD_COMPONENT_TAG", "PRECISION_TOOL_TAG" };
            // GameGridInventory admits owned hoppers before checking the bay's item filter.
            if (!inventory.IsTag("NO_HOPPER_INVENTORY_TAG"))
            {
                tags.Add("HOPPER_INTAKE_TAG");
                tags.Add("HOPPER_OUTLET_TAG");
            }
            return (new(AdmissionKind.Container, tags,
                new[] { "gun_part", "printer_plastic", "filament_spool", "screwdriver", "tazer", "stun_gun" }), null);
        }
        if (contentGrid && owner!.identifier == "storage_bay_chem")
            return (new(AdmissionKind.Container, new[] { "CHEMICAL_SUPPLIES", "LIQUID_CONTAINER_TAG", "NARCOTIC", "MEDICAL",
                "WATER_PURIFICATION_SUPPLY", "CHEMICAL_PRODUCT_TAG" }, new[] { "aquascan", "chem_scanner", "chem_module" }), null);
        // An empty callback list does not make a battery/module/attachment socket storage.
        return (new(AdmissionKind.Unsupported), "Equipment or unclassified inventory is not packing storage.");
    }
}
