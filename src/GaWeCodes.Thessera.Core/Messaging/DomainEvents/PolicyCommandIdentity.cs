using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace GaWeCodes.Thessera.Core.Messaging.DomainEvents;

internal static class PolicyCommandIdentity
{
    private static readonly Guid Namespace = new("5b0f6a6e-3c1d-4f7e-9a42-2d8c7e1b9f03");

    public static Guid For(Guid eventId, Type policyType, Type commandType, int ordinal)
    {
        var name = new StringBuilder()
            .Append(eventId.ToString("D")).Append('\n')
            .AppendStableName(policyType).Append('\n')
            .AppendStableName(commandType).Append('\n')
            .Append(ordinal.ToString(CultureInfo.InvariantCulture));

        var nameBytes = Encoding.UTF8.GetBytes(name.ToString());
        var input = new byte[16 + nameBytes.Length];
        Namespace.TryWriteBytes(input, bigEndian: true, out _);
        nameBytes.CopyTo(input, 16);

        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(input, hash);

        hash[6] = (byte)((hash[6] & 0x0F) | 0x80);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);

        return new Guid(hash[..16], bigEndian: true);
    }

    private static StringBuilder AppendStableName(this StringBuilder builder, Type type)
    {
        if (type.IsArray)
        {
            return builder
                .AppendStableName(type.GetElementType()!)
                .Append('[').Append(',', type.GetArrayRank() - 1).Append(']');
        }

        if (!type.IsGenericType)
        {
            return builder.Append(type.FullName);
        }

        builder.Append(type.GetGenericTypeDefinition().FullName).Append('<');

        var arguments = type.GetGenericArguments();
        for (var index = 0; index < arguments.Length; index++)
        {
            if (index > 0)
            {
                builder.Append(',');
            }

            builder.AppendStableName(arguments[index]);
        }

        return builder.Append('>');
    }
}
