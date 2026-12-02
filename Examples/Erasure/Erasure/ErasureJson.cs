using System.Text.Json;

namespace Erasure;

public static class ErasureJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        WriteIndented = true,
    };
}
