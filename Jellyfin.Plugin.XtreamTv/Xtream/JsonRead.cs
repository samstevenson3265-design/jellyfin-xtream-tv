using System.Globalization;
using System.Text.Json;

namespace Jellyfin.Plugin.XtreamTv.Xtream;

/// <summary>
/// Forgiving readers for Xtream JSON, where the same field can be a string, a number or missing.
/// </summary>
public static class JsonRead
{
    /// <summary>
    /// Reads a property as a string, whatever its JSON type.
    /// </summary>
    /// <param name="parent">The JSON object.</param>
    /// <param name="name">The property name.</param>
    /// <returns>The value as a string, or null.</returns>
    public static string? String(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "1",
            JsonValueKind.False => "0",
            _ => null
        };
    }

    /// <summary>
    /// Reads a property as a whole number.
    /// </summary>
    /// <param name="parent">The JSON object.</param>
    /// <param name="name">The property name.</param>
    /// <returns>The number, or null.</returns>
    public static int? Int(JsonElement parent, string name)
    {
        var text = String(parent, name);
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null;
    }

    /// <summary>
    /// Reads a property as a yes/no flag ("1", 1 or true count as yes).
    /// </summary>
    /// <param name="parent">The JSON object.</param>
    /// <param name="name">The property name.</param>
    /// <returns>True if the flag is set.</returns>
    public static bool Flag(JsonElement parent, string name)
    {
        return String(parent, name) == "1";
    }
}
