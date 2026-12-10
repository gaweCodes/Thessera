using System.Collections.Concurrent;

namespace GaWeCodes.Thessera.Persistence.EfCore.StateStored.PersonalData;

internal sealed class PersonalDataParameterRegistry
{
    private readonly ConcurrentDictionary<(Type Type, string Name), byte> _parameters = new(ParameterComparer.Instance);

    public void Register(Type parameterType, string parameterName) =>
        _parameters.TryAdd((parameterType, parameterName), 0);

    public bool Contains(Type parameterType, string parameterName) =>
        _parameters.ContainsKey((parameterType, parameterName));

    private sealed class ParameterComparer : IEqualityComparer<(Type Type, string Name)>
    {
        public static ParameterComparer Instance { get; } = new();

        public bool Equals((Type Type, string Name) x, (Type Type, string Name) y) =>
            x.Type == y.Type && string.Equals(x.Name, y.Name, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((Type Type, string Name) obj) =>
            HashCode.Combine(obj.Type, StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Name));
    }
}
