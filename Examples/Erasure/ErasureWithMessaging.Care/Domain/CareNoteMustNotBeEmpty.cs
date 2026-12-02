using GaWeCodes.Thessera.Domain.Rules;

namespace ErasureWithMessaging.Care;

public sealed record CareNoteMustNotBeEmpty(string? Note) : IDomainValidationRule
{
    public string Code => "care-note.empty";

    public string? Target => nameof(Note);

    public string Message => "A care note needs text.";

    public bool IsInvalid() => string.IsNullOrWhiteSpace(Note);
}
