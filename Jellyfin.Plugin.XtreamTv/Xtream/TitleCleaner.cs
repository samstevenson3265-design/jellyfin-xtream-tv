using System.Globalization;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.XtreamTv.Xtream;

/// <summary>
/// Tidies provider titles like "EN - The Matrix (1999)" into "The Matrix" and 1999.
/// </summary>
public static partial class TitleCleaner
{
    /// <summary>
    /// Splits a provider title into a clean name and, if present, a year.
    /// </summary>
    /// <param name="raw">The provider's title.</param>
    /// <returns>The clean name and year.</returns>
    public static (string Name, int? Year) Clean(string raw)
    {
        var name = raw.Trim();

        // Leading language/country tags: "EN - ", "UK: ", "|EN| ", "[4K] ", "4K-EN - ".
        for (var i = 0; i < 3; i++)
        {
            var stripped = LeadingTag().Replace(name, string.Empty, 1).TrimStart();
            if (stripped.Length == 0 || stripped == name)
            {
                break;
            }

            name = stripped;
        }

        int? year = null;
        var yearMatch = TrailingYear().Match(name);
        if (yearMatch.Success)
        {
            var parsed = int.Parse(yearMatch.Groups["year"].Value, CultureInfo.InvariantCulture);
            if (parsed >= 1900 && parsed <= System.DateTime.UtcNow.Year + 1)
            {
                year = parsed;
                var withoutYear = name[..yearMatch.Index].TrimEnd(' ', '-', '|', ':');
                if (withoutYear.Length > 0)
                {
                    name = withoutYear;
                }
            }
        }

        return (name, year);
    }

    /// <summary>
    /// Gets the A–Z group a title belongs in ("#" for titles starting with a number or symbol).
    /// </summary>
    /// <param name="name">A clean title.</param>
    /// <returns>"A" to "Z", or "#".</returns>
    public static string Letter(string name)
    {
        var trimmed = name.TrimStart();
        if (trimmed.StartsWith("The ", System.StringComparison.OrdinalIgnoreCase) && trimmed.Length > 4)
        {
            trimmed = trimmed[4..];
        }

        foreach (var c in trimmed)
        {
            if (char.IsLetter(c))
            {
                var upper = char.ToUpperInvariant(c);
                return upper is >= 'A' and <= 'Z' ? upper.ToString() : "#";
            }

            if (char.IsDigit(c))
            {
                return "#";
            }
        }

        return "#";
    }

    /// <summary>
    /// Tidies an episode title like "Show (2011) - S01E01 - Pilot" into "Pilot".
    /// </summary>
    /// <param name="raw">The provider's episode title.</param>
    /// <param name="episodeNumber">The episode number, for a fallback title.</param>
    /// <returns>The clean title.</returns>
    public static string CleanEpisodeTitle(string raw, int? episodeNumber)
    {
        var match = EpisodeCode().Match(raw);
        if (match.Success)
        {
            var after = raw[(match.Index + match.Length)..].Trim(' ', '-', '–', ':', '|', '.');
            if (after.Length > 0)
            {
                return after;
            }

            return episodeNumber is int n ? "Episode " + n.ToString(CultureInfo.InvariantCulture) : raw.Trim();
        }

        return raw.Trim();
    }

    [GeneratedRegex(@"\bS\d{1,3}\s*E\d{1,4}\b", RegexOptions.IgnoreCase)]
    private static partial Regex EpisodeCode();

    [GeneratedRegex(@"^\s*(\[[^\]]{1,10}\]|\|[^|]{1,10}\||(?=[A-Z0-9]*[A-Z])[A-Z0-9]{2,4}(-[A-Z]{2,4})?\s*[-:|]\s+)")]
    private static partial Regex LeadingTag();

    [GeneratedRegex(@"(\s*[\(\[](?<year>(19|20)\d{2})[\)\]]|\s+[-|]\s+(?<year>(19|20)\d{2}))\s*$")]
    private static partial Regex TrailingYear();
}
