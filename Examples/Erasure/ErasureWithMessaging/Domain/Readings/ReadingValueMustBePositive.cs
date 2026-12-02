using GaWeCodes.Thessera.Domain.Rules;

namespace ErasureWithMessaging;

public sealed record ReadingValueMustBePositive(int Value) : IDomainValidationRule
{
    public string Code => "reading.value.not-positive";

    public string? Target => nameof(Value);

    public string Message => "A reading's value must be positive.";

    public bool IsInvalid() => Value <= 0;
}
