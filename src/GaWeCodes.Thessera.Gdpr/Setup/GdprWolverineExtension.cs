using GaWeCodes.Thessera.Gdpr.Erasure;
using Wolverine;

namespace GaWeCodes.Thessera.Gdpr.Setup;

internal sealed class GdprWolverineExtension : IWolverineExtension
{
    public const string ErasureQueueName = "thessera-gdpr-erasures";

    public void Configure(WolverineOptions options)
    {
        options.Discovery.IncludeAssembly(typeof(EraseDataSubjectHandler).Assembly);

        options.PublishMessage<EraseDataSubject>()
            .ToLocalQueue(ErasureQueueName)
            .UseDurableInbox();
    }
}
