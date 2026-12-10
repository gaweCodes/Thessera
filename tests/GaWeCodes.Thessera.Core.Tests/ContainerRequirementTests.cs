namespace GaWeCodes.Thessera.Tests;

public sealed class ContainerRequirementTests
{
    [Fact]
    public void IsRequiredWhenTheVariableIsSet() =>
        Assert.True(ContainerRequirement.IsEnabled("1"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0")]
    [InlineData("false")]
    [InlineData("FALSE")]
    public void TreatsDisablingValuesAsUnset(string? value) =>
        Assert.False(ContainerRequirement.IsEnabled(value));
}
