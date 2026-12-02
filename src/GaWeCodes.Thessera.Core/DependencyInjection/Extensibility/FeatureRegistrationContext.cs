using Microsoft.Extensions.DependencyInjection;

namespace GaWeCodes.Thessera.Core.DependencyInjection.Extensibility;

/// <summary>
/// What a feature adapter is handed when it registers itself.
/// </summary>
/// <param name="services">The service collection being built.</param>
/// <param name="provisionsInfrastructure">Reads the host's provisioning choice when asked.</param>
public sealed class FeatureRegistrationContext(IServiceCollection services, Func<bool> provisionsInfrastructure)
{
    /// <summary>
    /// Gets the service collection to register the feature's services into.
    /// </summary>
    public IServiceCollection Services => services;

    /// <summary>
    /// Gets a value indicating whether this host may create schema on its own.
    /// </summary>
    /// <value>
    /// Read at the moment you ask, so it reflects the host's final choice rather than the order the
    /// calls happened to be written in.
    /// </value>
    public bool ProvisionsInfrastructure => provisionsInfrastructure();
}
