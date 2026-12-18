using System.Reflection;
using System.Runtime.CompilerServices;

namespace Tuck.Mod.Tests;

public class ScavengingReturnTests
{
    private sealed class FixtureItem : GameItem
    {
        public FixtureItem(long value, int count = 1) : base("scavenging-loot")
        {
            unitValue = value;
            unitCount = count;
            modifiedState = state.Clone();
        }

        public override void Validate() { }
        public override void Destroy() { }
    }

    private static T Raw<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

    private static void Field(object obj, Type type, string name, object value) =>
        type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(obj, value);

    private static GameGridInventory Ground(params GameItem[] items)
    {
        var ground = Raw<GameGridInventory>();
        Field(ground, typeof(GameGridInventory), "items", items.ToList());
        foreach (var item in items) item.parentInventory = ground;
        return ground;
    }

    [Theory]
    [InlineData(99, false)]
    [InlineData(100, true)]
    [InlineData(101, true)]
    [InlineData(1000, true)]
    public void ShowsExistingWarningAtOrAboveMinimum(long value, bool expected)
    {
        Assert.Equal(expected, ScavengingReturn.RequiresConfirmation(Ground(new FixtureItem(value)), 100f));
    }

    private static FixtureItem Container(long value, params GameItem[] items)
    {
        var bag = new FixtureItem(value);
        var window = Raw<PixelWindow>();
        Field(window, typeof(PixelWindow), "<childElement>k__BackingField", Ground(items));
        Field(bag, typeof(GameItem), "<contentWindow>k__BackingField", window);
        // A second window reference must not count the same contents twice.
        Field(bag, typeof(GameItem), "<examineWindow>k__BackingField", window);
        return bag;
    }

    [Fact]
    public void MinimumAppliesToCombinedStackAndContainerContents()
    {
        var bag = Container(20, new FixtureItem(10, count: 2));
        var ground = Ground(bag, new FixtureItem(20, count: 3));

        Assert.True(ScavengingReturn.RequiresConfirmation(ground, 100f));
        Assert.False(ScavengingReturn.RequiresConfirmation(ground, 101f));
    }

    [Theory]
    [InlineData(9, false)]
    [InlineData(10, true)]
    public void OnlyLostLootCountsTowardsTheMinimum(long bagValue, bool expected)
    {
        var stash = Container(40, new FixtureItem(500));
        stash.EnableTag(HiddenStashHelper.STASH_TAG);
        var bag = Container(bagValue, new FixtureItem(10, count: 2));
        var ground = Ground(stash, bag, new FixtureItem(10, count: 2));

        Assert.Equal(expected, ScavengingReturn.RequiresConfirmation(ground, 50f));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    public void ZeroMinimumNeverSkipsTheExistingWarning(long value)
    {
        Assert.True(ScavengingReturn.RequiresConfirmation(Ground(new FixtureItem(value)), 0f));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1000)]
    [InlineData(100000)]
    public void MaximumDisablesWarningRegardlessOfValueLeftBehind(long value)
    {
        Assert.False(ScavengingReturn.RequiresConfirmation(Ground(new FixtureItem(value)), 1000f));
    }
}
