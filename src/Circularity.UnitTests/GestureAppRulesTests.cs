using System.Collections.Generic;
using Circularity;
using Xunit;

namespace Circularity.UnitTests;

public class GestureAppRulesTests
{
    [Theory]
    [InlineData("EXPLORER", true, false)]
    [InlineData("Firefox", false, true)]
    [InlineData("dopus", false, true)]
    [InlineData(null, false, false)]
    [InlineData("", false, false)]
    [InlineData("  ", false, false)]
    public void Allows_UsesOnlyEnabledApps_AndRequiresAKnownProcess(string? name, bool onlyListed, bool allExceptListed)
    {
        var apps = new[] { new GestureApp("explorer", "File Explorer"), new GestureApp("firefox", "Firefox", false) };

        Assert.Equal(onlyListed, new GestureAppRules(GestureAppMode.OnlyListed, apps).Allows(name));
        Assert.Equal(allExceptListed, new GestureAppRules(GestureAppMode.AllExceptListed, apps).Allows(name));
    }

    [Fact]
    public void Allows_ReadsTheSnapshotEvenAfterTheListChanges()
    {
        var apps = new List<GestureApp> { new("explorer", "File Explorer") };
        var rules = new GestureAppRules(GestureAppMode.OnlyListed, apps);

        apps.Clear();
        apps.Add(new GestureApp("dopus", "Directory Opus"));

        Assert.True(rules.Allows("explorer"));
        Assert.False(rules.Allows("dopus"));
    }
}
