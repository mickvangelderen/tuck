// Pack capture subset of HiddenStashHelper.cs, Assembly-CSharp MVID 9b338c6b-82bc-46db-a458-3c72e76e2590.
public static class HiddenStashHelper
{
    public static bool IsStash(GameItem? item) => item?.IsTag("HIDDEN_STASH_TAG") ?? false;
}
