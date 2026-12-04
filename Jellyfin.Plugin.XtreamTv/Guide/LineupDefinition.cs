using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.XtreamTv.Guide;

/// <summary>
/// The channel line-up rules shipped with the plugin (Guide/lineup.json).
/// </summary>
public sealed class LineupDefinition
{
    /// <summary>
    /// Gets or sets the line-up's version. Changing it makes Jellyfin rebuild the guide.
    /// </summary>
    [JsonPropertyName("version")]
    public int Version { get; set; }

    /// <summary>
    /// Gets or sets the first number given to backup sports channels.
    /// </summary>
    [JsonPropertyName("backupStart")]
    public int BackupStart { get; set; } = 801;

    /// <summary>
    /// Gets or sets the groups whose spare versions are kept as backups.
    /// </summary>
    [JsonPropertyName("backupGroups")]
    public List<string> BackupGroups { get; set; } = [];

    /// <summary>
    /// Gets or sets the channel rules, in the order they are matched.
    /// </summary>
    [JsonPropertyName("channels")]
    public List<LineupRule> Channels { get; set; } = [];

    /// <summary>
    /// Loads the line-up shipped inside the plugin.
    /// </summary>
    /// <returns>The line-up.</returns>
    public static LineupDefinition LoadEmbedded()
    {
        var assembly = typeof(LineupDefinition).Assembly;
        using var stream = assembly.GetManifestResourceStream("Jellyfin.Plugin.XtreamTv.Guide.lineup.json")
            ?? throw new InvalidOperationException("The channel line-up is missing from the plugin.");
        return JsonSerializer.Deserialize<LineupDefinition>(stream)
            ?? throw new InvalidDataException("The channel line-up could not be read.");
    }
}

/// <summary>
/// One channel rule: which provider channels it takes, and the number and name it gives the best one.
/// </summary>
public sealed class LineupRule
{
    /// <summary>
    /// Gets or sets the channel number.
    /// </summary>
    [JsonPropertyName("n")]
    public int Number { get; set; }

    /// <summary>
    /// Gets or sets the name shown in the guide.
    /// </summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the group, e.g. "UK Sports".
    /// </summary>
    [JsonPropertyName("group")]
    public string Group { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the pattern a provider channel name must match (case doesn't matter).
    /// </summary>
    [JsonPropertyName("match")]
    public string Match { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the provider categories to look in.
    /// </summary>
    [JsonPropertyName("cats")]
    public List<string> Categories { get; set; } = [];

    /// <summary>
    /// Gets or sets a value indicating whether the matched channel's last word is added to the name
    /// (for regional feeds such as "Sportsnet East" / "Sportsnet West").
    /// </summary>
    [JsonPropertyName("nameFromLastWord")]
    public bool NameFromLastWord { get; set; }
}
