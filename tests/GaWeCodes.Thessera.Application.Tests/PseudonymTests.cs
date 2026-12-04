using GaWeCodes.Thessera.Application.Privacy;

namespace GaWeCodes.Thessera.Tests;

public sealed class PseudonymTests
{
    private const string Hash = "0U6YNuOUbxNczTgPNlc7STU5kPnbSXONq9xUC4WLU14";

    [Fact]
    public void Value_IsTheVersionAndTheHash()
    {
        var pseudonym = new Pseudonym(12, Hash);

        Assert.Equal(12, pseudonym.SecretVersion);
        Assert.Equal("12:" + Hash, pseudonym.Value);
        Assert.Equal(pseudonym.Value, pseudonym.ToString());
    }

    [Fact]
    public void Parse_ReadsBackWhatValueWrote()
    {
        var pseudonym = new Pseudonym(3, Hash);

        Assert.Equal(pseudonym, Pseudonym.Parse(pseudonym.Value));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("1:")]
    [InlineData(":abc")]
    [InlineData("0:abc")]
    [InlineData("01:abc")]
    [InlineData("+1:abc")]
    [InlineData("-1:abc")]
    [InlineData(" 1:abc")]
    [InlineData("99999999999:abc")]
    [InlineData("1:ab=")]
    [InlineData("1:a/b")]
    [InlineData("1:a+b")]
    [InlineData("1:a:b")]
    public void Parse_RefusesAnythingButTheCanonicalForm(string value)
    {
        Assert.Throws<FormatException>(() => Pseudonym.Parse(value));
    }

    [Theory]
    [InlineData(0, "abc")]
    [InlineData(-1, "abc")]
    public void Constructor_RefusesAVersionBelowOne(int version, string hash)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Pseudonym(version, hash));
    }

    [Theory]
    [InlineData("")]
    [InlineData("ab=")]
    [InlineData("a/b")]
    [InlineData("a:b")]
    public void Constructor_RefusesAHashThatIsNotBase64Url(string hash)
    {
        Assert.Throws<ArgumentException>(() => new Pseudonym(1, hash));
    }
}
