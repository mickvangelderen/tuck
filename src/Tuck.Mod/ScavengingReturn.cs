using System.Linq;
using HarmonyLib;

namespace Tuck.Mod;

/// <summary>Skips the scavenging leave warning when the lost loot is worth less than the configured minimum.</summary>
internal static class ScavengingReturn
{
    private static Options? _options;

    public static void Register(Options options) => _options = options;

    public static void Unregister() => _options = null;

    [HarmonyPrefix, HarmonyPatch(typeof(MapUIManager), nameof(MapUIManager.Return))]
    private static bool Prefix(MapUIManager __instance)
    {
        if (_options == null || __instance.Current is not DumpingGroundLocation
            || RequiresConfirmation(EmporiumEntry.Instance.afterhourInventory, _options.ScavengingLeaveWarningMinimumValue.Value))
        {
            return true;
        }

        // This is the warning's confirm action, including the game's transit guard, leave hooks and item handling.
        __instance.ReturnNow();
        return false;
    }

    internal static bool RequiresConfirmation(GameInventory ground, float minimumValue)
    {
        if (minimumValue <= 0f) return true;
        if (minimumValue >= 1000f) return false;

        // Follow GameInventory.GetTotalValue, excluding both the stash and its entire subtree.
        static bool IsLoose(GameItem item) => !HiddenStashHelper.IsStash(item);
        return GraphUtils.FindAllChildrenType<GameItem>(ground, filter: IsLoose, passthrough: IsLoose)
            .Sum(item => item.GetValue()) >= minimumValue;
    }
}
