using GaWeCodes.Thessera.Domain.Rules;

namespace CryptoShredding;

public sealed record WeightMustBePositive(decimal Kilograms) : IDomainValidationRule
{
    public string Code => "patient.weight.not_positive";

    public string? Target => nameof(Kilograms);

    public string Message => "A weight must be greater than zero.";

    public bool IsInvalid() => Kilograms <= 0;
}
