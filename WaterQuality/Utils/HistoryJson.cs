using System.Text.Json;

namespace WaterQuality.Utils;

internal static class HistoryJson
{
    internal static JsonElement Child(this JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var child) ? child : default;

    internal static string? Scalar(this JsonElement parent, string name)
    {
        var value = parent.Child(name);
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number when value.TryGetInt64(out _) || value.TryGetUInt64(out _) => value.GetRawText(),
            _ => null
        };
    }
}
