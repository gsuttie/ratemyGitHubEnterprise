using System.Text.Json;

namespace RateMyGitHubEnterprise.Services.GitHub;

/// <summary>Null-tolerant JSON readers: a missing or null property is "unknown", never an exception.</summary>
public static class Json
{
    public static JsonElement? Prop(this JsonElement el, params string[] path)
    {
        var current = el;
        foreach (var name in path)
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(name, out var next)) return null;
            current = next;
        }
        return current.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : current;
    }

    public static string? Str(this JsonElement el, params string[] path) =>
        el.Prop(path) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    public static bool? Bool(this JsonElement el, params string[] path) =>
        el.Prop(path) switch
        {
            { ValueKind: JsonValueKind.True } => true,
            { ValueKind: JsonValueKind.False } => false,
            _ => null
        };

    public static int? Int(this JsonElement el, params string[] path) =>
        el.Prop(path) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out var i) ? i : null;

    public static IEnumerable<JsonElement> Items(this JsonElement el, params string[] path) =>
        el.Prop(path) is { ValueKind: JsonValueKind.Array } v ? v.EnumerateArray() : [];

    /// <summary>"enabled" / "disabled" status objects used by security_and_analysis.</summary>
    public static bool? Enabled(this JsonElement el, params string[] path) =>
        el.Str([.. path, "status"]) switch { "enabled" => true, "disabled" => false, _ => null };

    /// <summary>Messages of a GraphQL response's errors.</summary>
    public static IEnumerable<string> Errors(this JsonElement root) =>
        root.Items("errors").Select(e => e.Str("message") ?? "").Where(m => m.Length > 0);

    /// <summary>True when a GraphQL response reports an error for the given field, so its null means "not allowed", not "none".</summary>
    public static bool HasErrorAt(this JsonElement root, string field) =>
        root.Items("errors").Any(e =>
            e.Prop("path") is not { ValueKind: JsonValueKind.Array } path ||
            path.EnumerateArray().Any(p => p.ValueKind == JsonValueKind.String && p.GetString() == field));
}
