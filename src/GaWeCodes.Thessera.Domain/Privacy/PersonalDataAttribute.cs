namespace GaWeCodes.Thessera.Domain.Privacy;

/// <summary>
/// Declares a property personal data, encrypted with its data subject's key wherever the payload is
/// persisted, and unreadable once that key is erased.
/// </summary>
/// <remarks>
/// The declaring type also needs a property marked <see cref="DataSubjectAttribute"/>. On a positional
/// record, write <c>[property: PersonalData]</c>. The marker alone protects nothing: without the
/// <c>GaWeCodes.Thessera.Gdpr</c> package wired, the field is persisted in plaintext.
/// </remarks>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class PersonalDataAttribute : Attribute
{
    /// <summary>
    /// Gets or sets what the property reads as once its subject is erased, in a form JSON can turn
    /// into the property's type — <c>"1900-01-01"</c> for a <see cref="DateOnly"/>, for example.
    /// </summary>
    /// <value>The default of the property's type when not set.</value>
    public object? Fallback { get; set; }
}
