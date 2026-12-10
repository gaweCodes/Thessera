using GaWeCodes.Thessera.Core.Messaging.DomainEvents;
using Microsoft.Extensions.DependencyInjection;

namespace GaWeCodes.Thessera.Core.ReadModels;

/// <summary>
/// Holds back the projections of an aggregate whose read models are being rebuilt without downtime.
/// </summary>
/// <remarks>
/// The messaging package asks it before it runs a projection; a consumer never calls it. Only
/// aggregates with an <c>IStagedReadModelRebuilder</c> are asked about, so the rest pay nothing.
/// </remarks>
public sealed class ProjectionParking
{
    private readonly IServiceProvider _serviceProvider;
    private readonly StagedRebuilderRegistry _registry;

    internal ProjectionParking(IServiceProvider serviceProvider, StagedRebuilderRegistry registry)
    {
        _serviceProvider = serviceProvider;
        _registry = registry;
    }

    /// <summary>
    /// Parks the projection of a domain event if its aggregate's read models are being rebuilt.
    /// </summary>
    /// <param name="envelope">The domain event the projection is for.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>
    /// <see langword="true"/> if the projection is parked and must not run now; it runs once the
    /// rebuild has finished.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="envelope"/> is <see langword="null"/>.</exception>
    public Task<bool> TryParkAsync(DomainEventEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        return _registry.Contains(envelope.AggregateName)
            && _serviceProvider.GetService<IReadModelRebuildGate>() is { } gate
            ? gate.TryParkAsync(envelope, cancellationToken)
            : Task.FromResult(false);
    }
}
