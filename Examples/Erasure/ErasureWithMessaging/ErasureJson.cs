using System.Text.Json;

namespace ErasureWithMessaging;

public static class ErasureJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        WriteIndented = true,
    };
}
