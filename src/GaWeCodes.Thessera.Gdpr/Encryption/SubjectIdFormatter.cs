using System.Globalization;
using GaWeCodes.Thessera.Core.Persistence;
using GaWeCodes.Thessera.Domain.Entities;

namespace GaWeCodes.Thessera.Gdpr.Encryption;

internal static class SubjectIdFormatter
{
    public static bool Supports(Type type)
    {
        var valueType = Nullable.GetUnderlyingType(type) ?? type;

        return typeof(IEntityKey).IsAssignableFrom(valueType)
            || valueType == typeof(Guid)
            || valueType == typeof(string)
            || valueType == typeof(int)
            || valueType == typeof(long);
    }

    public static string? Format(object? subject) => subject switch
    {
        null => null,
        IEntityKey key => EntityKeyFormatter.GetKeyValue(key),
        Guid guid when guid == Guid.Empty => throw new InvalidOperationException(
            "The data subject is the empty Guid. An empty identity is shared by every subject that was never " +
            "given one, so all of them would share one key and be erased together. Assign the identity first."),
        Guid guid => guid.ToString("D", CultureInfo.InvariantCulture),
        string { Length: 0 } => throw new InvalidOperationException(
            "The data subject is an empty string. An empty identity is shared by every subject that was never " +
            "given one, so all of them would share one key and be erased together. Assign the identity first."),
        string text => text,
        int number => FormatInteger(number),
        long number => FormatInteger(number),
        _ => throw new InvalidOperationException(
            $"The data subject has the type '{subject.GetType()}', which has no declared id format. Use a typed " +
            "key, Guid, string, int or long."),
    };

    private static string FormatInteger(long number) =>
        number < 0
            ? throw new InvalidOperationException(
                $"The data subject has the negative id {number.ToString(CultureInfo.InvariantCulture)}. A negative " +
                "number is almost always an uninitialised value or an error marker. Use non-negative ids.")
            : number.ToString("D", CultureInfo.InvariantCulture);
}
