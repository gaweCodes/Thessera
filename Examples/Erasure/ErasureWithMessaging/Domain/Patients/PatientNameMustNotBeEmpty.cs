using GaWeCodes.Thessera.Domain.Rules;

namespace ErasureWithMessaging;

public sealed record PatientNameMustNotBeEmpty(string? Name) : IDomainValidationRule
{
    public string Code => "patient.name.empty";

    public string? Target => nameof(Name);

    public string Message => "A patient needs a name.";

    public bool IsInvalid() => string.IsNullOrWhiteSpace(Name);
}
