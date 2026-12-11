using GaWeCodes.Thessera.Application.Privacy;
using Microsoft.Extensions.DependencyInjection;

namespace GaWeCodes.Thessera.Tests;

public sealed class KeyedPseudonymTests
{
    private const string Purpose = "user-identity";
    private const string Issuer = "https://login.example.com";
    private const string Subject = "Ada.Lovelace";
    private const string ThirdSecret = "QEFCQ0RFRkdISUpLTE1OT1BRUlNUVVZXWFlaW1xdXl8=";

    [Fact]
    public void Compute_IsHmacSha256OverTheLengthPrefixedPurposeAndParts_UnderTheCurrentSecret()
    {
        var pseudonymizer = Build(1, (1, GdprTestSupport.MasterKey));

        var pseudonym = pseudonymizer.Compute(Purpose, Issuer, Subject);

        Assert.Equal("1:0U6YNuOUbxNczTgPNlc7STU5kPnbSXONq9xUC4WLU14", pseudonym.Value);
    }

    [Fact]
    public void Compute_GivesTheSamePseudonymForTheSameIdentity()
    {
        var pseudonymizer = Build(1, (1, GdprTestSupport.MasterKey));

        Assert.Equal(pseudonymizer.Compute(Purpose, Issuer, Subject), pseudonymizer.Compute(Purpose, Issuer, Subject));
    }

    [Fact]
    public void Compute_GivesUnrelatedPseudonymsForAnotherPurpose()
    {
        var pseudonymizer = Build(1, (1, GdprTestSupport.MasterKey));

        Assert.NotEqual(pseudonymizer.Compute(Purpose, Issuer, Subject), pseudonymizer.Compute("support-ticket", Issuer, Subject));
    }

    [Fact]
    public void Compute_KeepsThePartsApart()
    {
        var pseudonymizer = Build(1, (1, GdprTestSupport.MasterKey));

        Assert.NotEqual(pseudonymizer.Compute(Purpose, "ab", "c"), pseudonymizer.Compute(Purpose, "a", "bc"));
    }

    [Fact]
    public void Compute_TakesThePartsAsTheyAre()
    {
        var pseudonymizer = Build(1, (1, GdprTestSupport.MasterKey));

        Assert.NotEqual(pseudonymizer.Compute(Purpose, Issuer, Subject), pseudonymizer.Compute(Purpose, Issuer, "ada.lovelace"));
    }

    [Fact]
    public void Compute_UsesTheCurrentSecret_AndNamesItsVersion()
    {
        var pseudonymizer = Build(2, (1, GdprTestSupport.MasterKey), (2, GdprTestSupport.OtherMasterKey));

        var pseudonym = pseudonymizer.Compute(Purpose, Issuer, Subject);

        Assert.Equal(2, pseudonymizer.CurrentSecretVersion);
        Assert.Equal("2:X4U4T9u6NKrEiAI6CEBTSwJREtmYdYgfthXKJRXdZA8", pseudonym.Value);
    }

    [Fact]
    public void ComputeUnderEverySecret_StartsWithTheCurrentSecret_ThenTheOthersByDescendingVersion()
    {
        var pseudonymizer = Build(2, (1, GdprTestSupport.MasterKey), (3, ThirdSecret), (2, GdprTestSupport.OtherMasterKey));

        var pseudonyms = pseudonymizer.ComputeUnderEverySecret(Purpose, Issuer, Subject);

        Assert.Equal([2, 3, 1], pseudonyms.Select(pseudonym => pseudonym.SecretVersion));
        Assert.Equal(pseudonymizer.Compute(Purpose, Issuer, Subject), pseudonyms[0]);
        Assert.Equal("1:0U6YNuOUbxNczTgPNlc7STU5kPnbSXONq9xUC4WLU14", pseudonyms[2].Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Compute_RefusesABlankPurpose(string purpose)
    {
        var pseudonymizer = Build(1, (1, GdprTestSupport.MasterKey));

        Assert.Throws<ArgumentException>(() => pseudonymizer.Compute(purpose, Subject));
    }

    [Fact]
    public void Compute_RefusesNoParts_AndANullPart()
    {
        var pseudonymizer = Build(1, (1, GdprTestSupport.MasterKey));

        Assert.Throws<ArgumentException>(() => pseudonymizer.Compute(Purpose));
        Assert.Throws<ArgumentException>(() => pseudonymizer.Compute(Purpose, Issuer, null!));
    }

    [Fact]
    public void Compute_AcceptsAnEmptyPart_AsDistinctFromAMissingOne()
    {
        var pseudonymizer = Build(1, (1, GdprTestSupport.MasterKey));

        Assert.NotEqual(pseudonymizer.Compute(Purpose, Subject), pseudonymizer.Compute(Purpose, Subject, string.Empty));
    }

    [Fact]
    public void Compute_RefusesAPartThatIsNotValidUnicode()
    {
        var pseudonymizer = Build(1, (1, GdprTestSupport.MasterKey));

        Assert.ThrowsAny<ArgumentException>(() => pseudonymizer.Compute(Purpose, "\uD800"));
    }

    [Fact]
    public async Task UseKeyedPseudonyms_RefusesACurrentVersionWithoutASecret()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => StartAsync(2, (1, GdprTestSupport.MasterKey)));
    }

    [Fact]
    public async Task UseKeyedPseudonyms_RefusesAVersionBelowOne()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => StartAsync(0, (0, GdprTestSupport.MasterKey)));
        await Assert.ThrowsAsync<ArgumentException>(() => StartAsync(1, (1, GdprTestSupport.MasterKey), (0, GdprTestSupport.OtherMasterKey)));
    }

    [Theory]
    [InlineData("not base64")]
    [InlineData("AAECAwQFBgcICQoLDA0ODw==")]
    [InlineData(" ")]
    public async Task UseKeyedPseudonyms_RefusesASecretThatIsNotAtLeast32Base64EncodedBytes(string secret)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => StartAsync(1, (1, secret)));
    }

    [Fact]
    public async Task UseKeyedPseudonyms_RefusesTheSameSecretUnderTwoVersions()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => StartAsync(2, (1, GdprTestSupport.MasterKey), (2, GdprTestSupport.MasterKey)));
    }

    [Fact]
    public void UseKeyedPseudonyms_RefusesNullSecretsAtOnce()
    {
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddThessera(options => options
            .UseKeyedPseudonyms(1, null!)));
    }

    [Fact]
    public async Task UseKeyedPseudonyms_LetsAMaintenanceJobStartWithoutTheSecrets()
    {
        await using var provider = await GdprTestSupport.BuildAndStartAsync(options => options
            .UseKeyedPseudonyms(1, new Dictionary<int, string>())
            .RunAsMaintenanceJob());

        Assert.Throws<ArgumentException>(provider.GetRequiredService<IPseudonymizer>);
    }

    [Fact]
    public async Task UseKeyedPseudonyms_KeepsTheSecretsAsTheyWereWhenWired()
    {
        var secrets = new Dictionary<int, string> { [1] = GdprTestSupport.MasterKey };
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddThessera(options => options.UseKeyedPseudonyms(1, secrets));
        secrets.Clear();
        await using var provider = services.BuildServiceProvider();

        await GdprTestSupport.RunGdprStartupChecksAsync(provider);

        Assert.Equal(1, provider.GetRequiredService<IPseudonymizer>().CurrentSecretVersion);
    }

    [Fact]
    public void UseKeyedPseudonyms_IsWiredOncePerHost()
    {
        var secrets = new Dictionary<int, string> { [1] = GdprTestSupport.MasterKey };

        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddThessera(options => options
            .UseKeyedPseudonyms(1, secrets)
            .UseKeyedPseudonyms(1, secrets)));
    }

    [Fact]
    public void UseKeyedPseudonyms_WorksAlongsideCryptoShredding()
    {
        using var provider = new ServiceCollection()
            .AddThessera(options => options
                .UseGdprReadOnly(_ => new InMemoryKeyStore())
                .UseKeyedPseudonyms(1, new Dictionary<int, string> { [1] = GdprTestSupport.OtherMasterKey }))
            .BuildServiceProvider();

        Assert.Equal(1, provider.GetRequiredService<IPseudonymizer>().CurrentSecretVersion);
    }

    private static IPseudonymizer Build(int currentSecretVersion, params (int Version, string Secret)[] secrets)
    {
        var configured = secrets.ToDictionary(secret => secret.Version, secret => secret.Secret);
        using var provider = new ServiceCollection()
            .AddThessera(options => options.UseKeyedPseudonyms(currentSecretVersion, configured))
            .BuildServiceProvider();

        return provider.GetRequiredService<IPseudonymizer>();
    }

    private static async Task StartAsync(int currentSecretVersion, params (int Version, string Secret)[] secrets)
    {
        var configured = secrets.ToDictionary(secret => secret.Version, secret => secret.Secret);
        await using var provider = await GdprTestSupport.BuildAndStartAsync(options => options
            .UseKeyedPseudonyms(currentSecretVersion, configured));
    }
}
