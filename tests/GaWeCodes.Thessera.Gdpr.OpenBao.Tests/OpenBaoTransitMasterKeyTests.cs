using System.Net;
using System.Security.Cryptography;
using System.Text;
using GaWeCodes.Thessera.Gdpr;
using GaWeCodes.Thessera.Gdpr.OpenBao;
using Microsoft.Extensions.Time.Testing;

namespace GaWeCodes.Thessera.Tests;

[Collection(OpenBaoCollectionDefinition.Name)]
public sealed class OpenBaoTransitMasterKeyTests(OpenBaoFixture openBao)
{
    [Fact]
    public async Task AKeyCreatedForASubject_UnwrapsToTheSameBytes_SynchronouslyAndAsynchronously()
    {
        Assert.SkipUnless(openBao.Available, openBao.SkipReason);
        using var masterKey = await HardenedKeyAsync();
        var subject = Guid.NewGuid().ToString();
        var key = new byte[32];

        var wrapped = masterKey.CreateKey(subject, key);

        Assert.Equal(1, wrapped.MasterKeyVersion);
        Assert.DoesNotContain(Convert.ToBase64String(key), wrapped.Ciphertext, StringComparison.Ordinal);
        Assert.Equal(key, masterKey.Unwrap(subject, wrapped));
        Assert.Equal(key, await masterKey.UnwrapAsync(subject, wrapped, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AKeyUnwrappedForAnotherSubject_IsACryptographicFailure()
    {
        Assert.SkipUnless(openBao.Available, openBao.SkipReason);
        using var masterKey = await HardenedKeyAsync();
        var wrapped = masterKey.CreateKey(Guid.NewGuid().ToString(), new byte[32]);

        Assert.Throws<CryptographicException>(() => masterKey.Unwrap(Guid.NewGuid().ToString(), wrapped));
    }

    [Fact]
    public async Task Rotating_RewrapsToTheLatestVersion_AndRetiringTheOldOneLeavesOnlyRewrappedKeysReadable()
    {
        Assert.SkipUnless(openBao.Available, openBao.SkipReason);
        var name = TransitKeys.NewName();
        await TransitKeys.CreateAsync(openBao, name);
        using var masterKey = new OpenBaoTransitMasterKey(await TransitKeys.OwnerAsync(openBao, name));
        var subject = Guid.NewGuid().ToString();
        var key = new byte[32];
        var wrapped = masterKey.CreateKey(subject, key);

        await TransitKeys.RotateAsync(openBao, name);
        var rewrapped = await masterKey.RewrapAsync(subject, wrapped, TestContext.Current.CancellationToken);
        await TransitKeys.RetireBelowAsync(openBao, name, 2);

        Assert.Equal(2, rewrapped.MasterKeyVersion);
        Assert.Equal(key, masterKey.Unwrap(subject, rewrapped));
        Assert.Throws<CryptographicException>(() => masterKey.Unwrap(subject, wrapped));
        Assert.Equal(new MasterKeyVersions(2, 2), await masterKey.GetVersionsAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("""{"type":"aes256-gcm96"}""", "derived")]
    [InlineData("""{"type":"aes256-gcm96","derived":true,"exportable":true}""", "exportable")]
    [InlineData("""{"type":"chacha20-poly1305","derived":true}""", "type")]
    public async Task ATransitKeyThatIsNotHardened_IsRefused(string settings, string violation)
    {
        Assert.SkipUnless(openBao.Available, openBao.SkipReason);
        var name = TransitKeys.NewName();
        await TransitKeys.CreateAsync(openBao, name, settings);
        using var masterKey = new OpenBaoTransitMasterKey(await TransitKeys.OwnerAsync(openBao, name));

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => masterKey.GetVersionsAsync(TestContext.Current.CancellationToken));

        Assert.Contains(violation, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AReaderRole_CanUnwrapButNotCreateOrRewrap()
    {
        Assert.SkipUnless(openBao.Available, openBao.SkipReason);
        var name = TransitKeys.NewName();
        await TransitKeys.CreateAsync(openBao, name);
        using var owner = new OpenBaoTransitMasterKey(await TransitKeys.OwnerAsync(openBao, name));
        using var reader = new OpenBaoTransitMasterKey(await TransitKeys.ReaderAsync(openBao, name));
        var subject = Guid.NewGuid().ToString();
        var key = new byte[32];
        var wrapped = owner.CreateKey(subject, key);

        Assert.Equal(key, reader.Unwrap(subject, wrapped));
        Assert.Throws<InvalidOperationException>(() => reader.CreateKey(subject, new byte[32]));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => reader.RewrapAsync(subject, wrapped, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AWrongSecretId_FailsTheLogin()
    {
        Assert.SkipUnless(openBao.Available, openBao.SkipReason);
        var name = TransitKeys.NewName();
        await TransitKeys.CreateAsync(openBao, name);
        var options = await TransitKeys.OwnerAsync(openBao, name);
        using var masterKey = new OpenBaoTransitMasterKey(new OpenBaoTransitOptions
        {
            Address = options.Address,
            KeyName = name,
            RoleId = options.RoleId,
            SecretId = Guid.NewGuid().ToString(),
        });

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => masterKey.GetVersionsAsync(TestContext.Current.CancellationToken));

        Assert.Contains("AppRole login", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://openbao.example:8200")]
    [InlineData("ftp://localhost:8200")]
    public void AnUnencryptedAddressOffTheLoopback_IsRefused(string address)
    {
        Assert.Throws<ArgumentException>(() => new OpenBaoTransitMasterKey(Options(new Uri(address))));
    }

    [Fact]
    public void AWrappedKeyWhoseVersionDoesNotMatchItsCiphertext_IsRefusedBeforeAnythingIsSent()
    {
        using var masterKey = new OpenBaoTransitMasterKey(Options(new Uri("https://openbao.example:8200")));

        Assert.Throws<CryptographicException>(
            () => masterKey.Unwrap("subject", new WrappedDataSubjectKey("vault:v2:AAAA", 1)));
        Assert.Throws<CryptographicException>(
            () => masterKey.Unwrap("subject", new WrappedDataSubjectKey("not-a-transit-ciphertext", 1)));
    }

    [Fact]
    public async Task AnInjectedClientAndClock_CarryTheRequests_RenewTheLogin_AndOutliveTheMasterKey()
    {
        var time = new FakeTimeProvider();
        using var openBao = new ScriptedOpenBao();
        using var client = new HttpClient(openBao);
        var wrapped = new WrappedDataSubjectKey("vault:v1:AAAA", 1);

        using (var masterKey = new OpenBaoTransitMasterKey(Options(new Uri("https://openbao.example:8200")), client, time))
        {
            await masterKey.UnwrapAsync("subject", wrapped, TestContext.Current.CancellationToken);
            await masterKey.UnwrapAsync("subject", wrapped, TestContext.Current.CancellationToken);
            time.Advance(TimeSpan.FromMinutes(41));
            await masterKey.UnwrapAsync("subject", wrapped, TestContext.Current.CancellationToken);
        }

        Assert.Equal(
            ["/v1/auth/approle/login", "/v1/transit/decrypt/key", "/v1/transit/decrypt/key", "/v1/auth/approle/login", "/v1/transit/decrypt/key"],
            openBao.Paths);
        using var afterDispose = await client.GetAsync(new Uri("https://openbao.example:8200/v1/sys/health"), TestContext.Current.CancellationToken);
        Assert.True(afterDispose.IsSuccessStatusCode);
    }

    private static OpenBaoTransitOptions Options(Uri address) =>
        new() { Address = address, KeyName = "key", RoleId = "role", SecretId = "secret" };

    private async Task<OpenBaoTransitMasterKey> HardenedKeyAsync()
    {
        var name = TransitKeys.NewName();
        await TransitKeys.CreateAsync(openBao, name);
        return new OpenBaoTransitMasterKey(await TransitKeys.OwnerAsync(openBao, name));
    }

    private sealed class ScriptedOpenBao : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Paths.Add(path);

            var body = path.EndsWith("/login", StringComparison.Ordinal)
                ? """{"auth":{"client_token":"token","lease_duration":3600}}"""
                : $$$"""{"data":{"plaintext":"{{{Convert.ToBase64String(new byte[32])}}}"}}""";

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }
}
