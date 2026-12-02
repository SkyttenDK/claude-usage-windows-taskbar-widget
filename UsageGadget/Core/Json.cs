using System.Text.Json.Nodes;

namespace UsageGadget.Core;

/// <summary>Safe scalar reads from untrusted JSON. Never throws on a type mismatch.</summary>
internal static class Json
{
    public static JsonNode? Parse(string text)
    {
        try { return JsonNode.Parse(text); }
        catch (System.Text.Json.JsonException) { return null; }
    }

    public static string? Str(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public static double? Num(JsonNode? node)
    {
        if (node is not JsonValue v) return null;
        if (v.TryGetValue<double>(out var d)) return double.IsFinite(d) ? d : null;
        if (v.TryGetValue<long>(out var l)) return l;
        return null;
    }

    public static long? Long(JsonNode? node)
    {
        if (node is not JsonValue v) return null;
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<double>(out var d) && double.IsFinite(d)) return (long)d;
        return null;
    }

    /// <summary>Reads one claim from a JWT payload without validating the signature.</summary>
    public static JsonNode? JwtClaim(string jwt, string claim)
    {
        var parts = jwt.Split('.');
        if (parts.Length < 2) return null;
        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight((payload.Length + 3) / 4 * 4, '=');
            var bytes = Convert.FromBase64String(payload);
            return (Parse(System.Text.Encoding.UTF8.GetString(bytes)) as JsonObject)?[claim];
        }
        catch (FormatException) { return null; }
    }
}
