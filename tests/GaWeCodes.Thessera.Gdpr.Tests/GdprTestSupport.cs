using GaWeCodes.Thessera.Core.DependencyInjection;
using GaWeCodes.Thessera.Core.Startup;
using Microsoft.Extensions.DependencyInjection;

namespace GaWeCodes.Thessera.Tests;

internal static class GdprTestSupport
{
    public const string MasterKey = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";

    public const string OtherMasterKey = "Hx4dHBsaGRgXFhUUExIREA8ODQwLCgkIBwYFBAMCAQA=";

    public static async Task<ServiceProvider> BuildAndStartAsync(Action<ThesseraOptions> configure)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddThessera(configure);
        var provider = services.BuildServiceProvider();

        try
        {
            await RunGdprStartupChecksAsync(provider);
            return provider;
        }
        catch
        {
            await provider.DisposeAsync();
            throw;
        }
    }

    public static async Task RunGdprStartupChecksAsync(IServiceProvider provider)
    {
        foreach (var check in provider.GetServices<IStartupCheck>())
        {
            if (check.Phase == StartupPhase.BeforeHostedServicesStart
                && check.GetType().Assembly == typeof(GdprExtensions).Assembly)
            {
                await check.RunAsync(TestContext.Current.CancellationToken);
            }
        }
    }
}
