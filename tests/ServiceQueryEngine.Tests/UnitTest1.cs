namespace ServiceQueryEngine.Tests;

public class SettingsTests
{
    [Fact]
    public void DefaultsDisableAllExecutionAndMutations()
    {
        var settings = new ServiceQueryEngine.Settings();
        Assert.False(settings.MutationsEnabled);
        Assert.Empty(settings.Environments);
        Assert.Throws<ServiceQueryEngine.EngineException>(() =>
            settings.Endpoint("production", "artsoft"));
    }
}
