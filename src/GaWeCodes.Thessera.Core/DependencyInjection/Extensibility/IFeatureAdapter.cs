namespace GaWeCodes.Thessera.Core.DependencyInjection.Extensibility;

/// <summary>
/// What a package that is neither a store nor a transport hands to <c>UseFeature</c> to announce itself.
/// </summary>
/// <remarks>
/// A package normally wraps its adapter in a named entry point rather than exposing the adapter itself.
/// </remarks>
public interface IFeatureAdapter
{
    /// <summary>
    /// Gets the name this feature is called by in diagnostics and startup messages, usually the entry
    /// point a consumer typed.
    /// </summary>
    string Description { get; }

    /// <summary>
    /// Registers everything this feature needs.
    /// </summary>
    /// <param name="context">The service collection and whether the host may provision infrastructure.</param>
    void Register(FeatureRegistrationContext context);
}
