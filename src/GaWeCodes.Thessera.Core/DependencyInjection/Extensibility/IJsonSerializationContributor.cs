using System.Text.Json;

namespace GaWeCodes.Thessera.Core.DependencyInjection.Extensibility;

/// <summary>
/// Adds to the <c>System.Text.Json</c> options every persisted payload is serialized with — stored
/// events, domain-event envelopes and the messages of the runtime.
/// </summary>
/// <remarks>
/// Register it as an enumerable singleton. It is applied after the typed-key converter and before
/// the options are first used, once per set of options.
/// </remarks>
public interface IJsonSerializationContributor
{
    /// <summary>
    /// Extends the options.
    /// </summary>
    /// <param name="options">The options, not yet used and therefore still mutable.</param>
    void Apply(JsonSerializerOptions options);
}
