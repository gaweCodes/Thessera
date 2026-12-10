using System.Collections.Immutable;

namespace GaWeCodes.Thessera.Gdpr.Encryption;

internal static class SubjectScope
{
    private static readonly AsyncLocal<ImmutableStack<Owner>> Owners = new();

    public static string? CurrentSubjectId
    {
        get
        {
            var owners = Owners.Value;

            if (owners is null || owners.IsEmpty)
            {
                return null;
            }

            var owner = owners.Peek();

            return owner.Contract.SubjectOf(owner.Instance);
        }
    }

    public static void Enter(PersonalDataContract contract, object instance) =>
        Owners.Value = (Owners.Value ?? ImmutableStack<Owner>.Empty).Push(new Owner(contract, instance));

    public static void Leave()
    {
        if (Owners.Value is { IsEmpty: false } owners)
        {
            Owners.Value = owners.Pop();
        }
    }

    private sealed record Owner(PersonalDataContract Contract, object Instance);
}
