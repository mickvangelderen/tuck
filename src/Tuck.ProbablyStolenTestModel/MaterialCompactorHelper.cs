// Pack capture subset of MaterialCompactorHelper.cs, Assembly-CSharp MVID 9b338c6b-82bc-46db-a458-3c72e76e2590.
public static class MaterialCompactorHelper
{
    public const string TOOL_TAG = "MATERIAL_COMPACTOR_TOOL_TAG";

    public static GameGridInventory? GetGrid(GameItem tool) =>
        GraphUtils.FindChildrenType<GameGridInventory>(tool).FirstOrDefault();
}
