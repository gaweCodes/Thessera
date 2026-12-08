using System.Text.Json;
using GaWeCodes.Thessera.Gdpr.OpenBao;
using GaWeCodes.Thessera.Tests;
using Npgsql;

namespace CryptoShredding.Tests;

[Collection(BrokerAndDatabaseCollection.Name)]
public sealed class CryptoShreddingOpenBaoTests(PostgreSqlFixture postgres, RabbitMqFixture rabbit, OpenBaoFixture openBao)
{
    [Fact]
    public async Task RotatingTheMasterKey_RewrapsTheStoredKeys_AndThePatientStaysReadable()
    {
        var settings = await ProvisionAsync();
        var connectionString = await CreateOwnDatabaseAsync("thessera_crypto_shredding_openbao");
        await using var app = await CryptoShreddingApplication.StartAsync(
            connectionString,
            rabbit.ConnectionUri,
            openBao: settings,
            cancellationToken: TestContext.Current.CancellationToken);

        var registered = await app.RegisterPatientAsync("Mary Jackson", new DateOnly(1815, 12, 10), TestContext.Current.CancellationToken);
        Assert.True(registered.IsSuccess);
        var patientId = registered.Value.Id;

        Assert.Equal(0, await app.RewrapStoredKeysAsync(TestContext.Current.CancellationToken));
        await openBao.AdministerAsync(HttpMethod.Post, $"transit/keys/{settings.Patients.KeyName}/rotate");
        Assert.Equal(1, await app.RewrapStoredKeysAsync(TestContext.Current.CancellationToken));
        await openBao.AdministerAsync(HttpMethod.Post, $"transit/keys/{settings.Patients.KeyName}/config", """{"min_decryption_version":2}""");

        var status = await app.ReadMasterKeyStatusAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, status.LatestVersion);
        Assert.Equal(2, status.OldestDecryptableVersion);
        Assert.Equal(1, status.StoredKeysByVersion[2]);

        var patient = await app.FindPatientAsync(patientId, TestContext.Current.CancellationToken);
        Assert.NotNull(patient);
        Assert.Equal("Mary Jackson", patient.Name);
    }

    private async Task<OpenBaoMasterKeySettings> ProvisionAsync()
    {
        Assert.SkipUnless(postgres.Available, postgres.SkipReason);
        Assert.SkipUnless(rabbit.Available, rabbit.SkipReason);
        Assert.SkipUnless(openBao.Available, openBao.SkipReason);

        var keyName = "thessera-example-" + Guid.NewGuid().ToString("N");
        await openBao.AdministerAsync(HttpMethod.Post, $"transit/keys/{keyName}", """{"type":"aes256-gcm96","derived":true}""");

        var patients = await CreateAppRoleAsync(keyName, $$"""
            path "transit/datakey/plaintext/{{keyName}}" { capabilities = ["update"] }
            path "transit/decrypt/{{keyName}}" { capabilities = ["update"] }
            path "transit/rewrap/{{keyName}}" { capabilities = ["update"] }
            path "transit/keys/{{keyName}}" { capabilities = ["read"] }
            """);
        var care = await CreateAppRoleAsync(keyName, $$"""
            path "transit/decrypt/{{keyName}}" { capabilities = ["update"] }
            path "transit/keys/{{keyName}}" { capabilities = ["read"] }
            """);

        return new OpenBaoMasterKeySettings(patients, care);
    }

    private async Task<OpenBaoTransitOptions> CreateAppRoleAsync(string keyName, string policy)
    {
        var role = "role-" + Guid.NewGuid().ToString("N");
        await openBao.AdministerAsync(HttpMethod.Put, $"sys/policies/acl/{role}", JsonSerializer.Serialize(new { policy }));
        await openBao.AdministerAsync(
            HttpMethod.Post,
            $"auth/approle/role/{role}",
            JsonSerializer.Serialize(new { token_policies = new[] { role }, token_ttl = "5m" }));

        var roleId = Field(await openBao.AdministerAsync(HttpMethod.Get, $"auth/approle/role/{role}/role-id"), "role_id");
        var secretId = Field(await openBao.AdministerAsync(HttpMethod.Post, $"auth/approle/role/{role}/secret-id"), "secret_id");

        return new OpenBaoTransitOptions { Address = openBao.Address, KeyName = keyName, RoleId = roleId, SecretId = secretId };
    }

    private async Task<string> CreateOwnDatabaseAsync(string databaseName)
    {
        var maintenance = new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = "postgres", Pooling = false };
        var connection = new NpgsqlConnection(maintenance.ConnectionString);
        await using (connection)
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);

            var exists = new NpgsqlCommand("select 1 from pg_database where datname = @name", connection);
            await using (exists)
            {
                exists.Parameters.AddWithValue("name", databaseName);
                if (await exists.ExecuteScalarAsync(TestContext.Current.CancellationToken) is null)
                {
                    var create = new NpgsqlCommand($"create database \"{databaseName}\"", connection);
                    await using (create)
                    {
                        await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
                    }
                }
            }
        }

        return new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = databaseName }.ConnectionString;
    }

    private static string Field(string response, string name)
    {
        using var document = JsonDocument.Parse(response);
        return document.RootElement.GetProperty("data").GetProperty(name).GetString()!;
    }
}
