using System.Text.Json;

namespace Persistence;

// OPENJSON WITH can silently truncate text or round decimals. Reject lossy projections.
internal static class Projection
{
    public static string Encode(object value)
    {
        var json = JsonSerializer.Serialize(value);
        using var doc = JsonDocument.Parse(json);
        foreach (var collection in doc.RootElement.EnumerateObject())
            foreach (var row in collection.Value.EnumerateArray())
                foreach (var item in row.EnumerateObject())
                {
                    if (item.Value.ValueKind == JsonValueKind.Number)
                        Exact(item.Value.GetDecimal());
                    if (item.Value.ValueKind != JsonValueKind.String) continue;
                    var text = item.Value.GetString()!;
                    var wide = item.Name is "Title" or "Explanation" or "Formula" or "JsonPath" or "Conversion"
                        or "ArrayPath" or "Literal" or "Fallback" or "Operand" or "Second" or "Risk" or "Provenance";
                    if (text.Length > (wide ? 500 : 64) || (!wide && text.Any(c => c > 127)))
                        throw new InvalidDataException("Unrepresentable field " + item.Name);
                }
        return json;
    }

    public static void Exact(decimal? value)
    {
        if (value is decimal n && (Math.Abs(n) >= 1000000000000000m || Math.Round(n, 8) != n))
            throw new InvalidDataException("Expected decimal(23,8)");
    }
}
