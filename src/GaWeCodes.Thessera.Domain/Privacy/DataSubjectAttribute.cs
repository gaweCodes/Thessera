namespace GaWeCodes.Thessera.Domain.Privacy;

/// <summary>
/// Declares the property whose value identifies the data subject the type's
/// <see cref="PersonalDataAttribute"/> properties belong to.
/// </summary>
/// <remarks>
/// One per type. Its value is a typed key, a <see cref="Guid"/>, a non-negative <see cref="int"/> or
/// <see cref="long"/>, or a non-empty <see cref="string"/>. On a positional record, write
/// <c>[property: DataSubject]</c>.
/// </remarks>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class DataSubjectAttribute : Attribute;
