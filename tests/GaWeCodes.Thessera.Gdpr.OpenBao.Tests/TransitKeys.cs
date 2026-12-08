using System.Text.Json;
using GaWeCodes.Thessera.Gdpr.OpenBao;

namespace GaWeCodes.Thessera.Tests;

internal static class TransitKeys
{
    public const string Hardened = """{"type":"aes256-gcm96","derived":true}""";

    public static string NewName() => "thessera-" + Guid.NewGuid().ToString("N");

    public static Task CreateAsync(OpenBaoFixture openBao, string name, string settings = Hardened) =>
        openBao.AdministerAsync(HttpMethod.Post, $"transit/keys/{name}", settings);

    public static Task RotateAsync(OpenBaoFixture openBao, string name) =>
        openBao.AdministerAsync(HttpMethod.Post, $"transit/keys/{name}/rotate");

    public static Task RetireBelowAsync(OpenBaoFixture openBao, string name, int version) =>
        openBao.AdministerAsync(HttpMethod.Post, $"transit/keys/{name}/config", $$"""{"min_decryption_version":{{version}}}""");

    public static Task<OpenBaoTransitOptions> OwnerAsync(OpenBaoFixture openBao, string name) =>
        AppRoleAsync(openBao, name, $$"""
            path "transit/datakey/plaintext/{{name}}" { capabilities = ["update"] }
            path "transit/decrypt/{{name}}" { capabilities = ["update"] }
            path "transit/rewrap/{{name}}" { capabilities = ["update"] }
            path "transit/keys/{{name}}" { capabilities = ["read"] }
            """);

    public static Task<OpenBaoTransitOptions> ReaderAsync(OpenBaoFixture openBao, string name) =>
        AppRoleAsync(openBao, name, $$"""
            path "transit/decrypt/{{name}}" { capabilities = ["update"] }
            path "transit/keys/{{name}}" { capabilities = ["read"] }
            """);

    private static async Task<OpenBaoTransitOptions> AppRoleAsync(OpenBaoFixture openBao, string keyName, string policy)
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

    private static string Field(string response, string name)
    {
        using var document = JsonDocument.Parse(response);
        return document.RootElement.GetProperty("data").GetProperty(name).GetString()!;
    }
}
