using System.Net.Http.Headers;
using System.Text;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace GaWeCodes.Thessera.Tests;

public sealed class OpenBaoFixture : IAsyncLifetime
{
    private const int Port = 8200;
    private const string RootToken = "root";

    private IContainer? _container;
    private HttpClient? _admin;

    public Uri Address { get; private set; } = new("http://localhost");

    public bool Available { get; private set; }

    public string SkipReason { get; private set; } = string.Empty;

    public async ValueTask InitializeAsync()
    {
        try
        {
            _container = new ContainerBuilder("openbao/openbao:2.7.3")
                .WithEnvironment("BAO_DEV_ROOT_TOKEN_ID", RootToken)
                .WithEnvironment("BAO_DEV_LISTEN_ADDRESS", $"0.0.0.0:{Port}")
                .WithPortBinding(Port, assignRandomHostPort: true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(
                    request => request.ForPort(Port).ForPath("/v1/sys/health")))
                .Build();
            await _container.StartAsync();

            Address = new UriBuilder(Uri.UriSchemeHttp, _container.Hostname, _container.GetMappedPublicPort(Port)).Uri;
            _admin = new HttpClient { BaseAddress = new Uri(Address, "v1/") };
            _admin.DefaultRequestHeaders.Add("X-Vault-Token", RootToken);

            await AdministerAsync(HttpMethod.Post, "sys/auth/approle", """{"type":"approle"}""");
            await AdministerAsync(HttpMethod.Post, "sys/mounts/transit", """{"type":"transit"}""");
            Available = true;
        }
        catch (DockerUnavailableException exception) when (!ContainerRequirement.ContainersRequired)
        {
            Available = false;
            SkipReason = $"OpenBao Testcontainer could not be started (Docker required): {exception.Message}";
        }
    }

    public async Task<string> AdministerAsync(HttpMethod method, string path, string? body = null)
    {
        ArgumentNullException.ThrowIfNull(_admin);

        using var request = new HttpRequestMessage(method, path);

        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, new MediaTypeHeaderValue("application/json"));
        }

        using var response = await _admin.SendAsync(request);
        var content = await response.Content.ReadAsStringAsync();

        return response.IsSuccessStatusCode
            ? content
            : throw new InvalidOperationException($"OpenBao answered {(int)response.StatusCode} to {method} {path}: {content}");
    }

    public async ValueTask DisposeAsync()
    {
        _admin?.Dispose();

        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}
