using System.Text.Json;

namespace CryptoShredding;

public static class CryptoShreddingJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        WriteIndented = true,
    };
}
