using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Model.Channels;

namespace Jellyfin.Plugin.XtreamTv.Channels;

/// <summary>
/// One entry of a list that may need splitting into smaller folders.
/// </summary>
/// <typeparam name="T">The provider item.</typeparam>
/// <param name="Value">The provider item.</param>
/// <param name="Name">The clean display name.</param>
/// <param name="Letter">"A" to "Z" or "#".</param>
/// <param name="Added">When the provider added or last updated it.</param>
public sealed record SplitEntry<T>(T Value, string Name, string Letter, DateTime? Added);

/// <summary>
/// Either a list of sub-folders, or the entries to show.
/// </summary>
/// <typeparam name="T">The provider item.</typeparam>
/// <param name="Folders">Sub-folders to show, or null.</param>
/// <param name="Entries">Entries to show, or null.</param>
public sealed record SplitResult<T>(List<ChannelItemInfo>? Folders, IEnumerable<SplitEntry<T>>? Entries);

/// <summary>
/// Keeps folders small. Jellyfin adds every item of a folder to its database the first time the folder
/// is opened (a fraction of a second each), so big lists are split into "Recently added", A–Z and,
/// for very busy letters, alphabetical ranges.
/// </summary>
public static class FolderSplitter
{
    /// <summary>Lists longer than this are split.</summary>
    public const int SplitAbove = 80;

    /// <summary>How many items "Recently added" shows.</summary>
    public const int RecentCount = 40;

    /// <summary>How many items each alphabetical range holds.</summary>
    public const int RangeSize = 60;

    /// <summary>The name of the "Recently added" folder.</summary>
    public const string RecentName = "Recently added";

    private const string RecentSuffix = "~new";
    private const string LetterSuffix = "~az~";
    private const char RangeSeparator = '~';

    /// <summary>
    /// Works out what to show for a folder id.
    /// </summary>
    /// <typeparam name="T">The provider item.</typeparam>
    /// <param name="all">Everything in the category, in the provider's order.</param>
    /// <param name="baseId">The category folder id, e.g. "vodcat_12".</param>
    /// <param name="rest">What follows the base id in the requested folder id ("" for the category itself).</param>
    /// <returns>The folders or entries to show.</returns>
    public static SplitResult<T> Resolve<T>(IReadOnlyList<SplitEntry<T>> all, string baseId, string rest)
    {
        if (rest == RecentSuffix)
        {
            return new SplitResult<T>(null, all.OrderByDescending(e => e.Added ?? DateTime.MinValue).Take(RecentCount));
        }

        if (rest.StartsWith(LetterSuffix, StringComparison.Ordinal))
        {
            var letterPart = rest[LetterSuffix.Length..];
            var rangeAt = letterPart.IndexOf(RangeSeparator, StringComparison.Ordinal);
            var letter = rangeAt >= 0 ? letterPart[..rangeAt] : letterPart;
            var group = all.Where(e => e.Letter == letter).OrderBy(e => SortKey(e.Name), StringComparer.OrdinalIgnoreCase).ToList();

            if (rangeAt >= 0 && int.TryParse(letterPart[(rangeAt + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var rangeIndex))
            {
                return new SplitResult<T>(null, group.Skip(rangeIndex * RangeSize).Take(RangeSize));
            }

            if (group.Count <= SplitAbove)
            {
                return new SplitResult<T>(null, group);
            }

            var ranges = new List<ChannelItemInfo>();
            for (var i = 0; i * RangeSize < group.Count; i++)
            {
                var chunk = group.Skip(i * RangeSize).Take(RangeSize).ToList();
                ranges.Add(Folder(
                    baseId + LetterSuffix + letter + RangeSeparator + i.ToString(CultureInfo.InvariantCulture),
                    Prefix(chunk[0].Name) + " – " + Prefix(chunk[^1].Name)));
            }

            return new SplitResult<T>(ranges, null);
        }

        if (all.Count <= SplitAbove)
        {
            return new SplitResult<T>(null, all);
        }

        var folders = new List<ChannelItemInfo>();
        if (all.Any(e => e.Added.HasValue))
        {
            folders.Add(Folder(baseId + RecentSuffix, RecentName));
        }

        folders.AddRange(all
            .GroupBy(e => e.Letter)
            .OrderBy(g => g.Key == "#" ? "0" : g.Key, StringComparer.Ordinal)
            .Select(g => Folder(
                baseId + LetterSuffix + g.Key,
                string.Format(CultureInfo.InvariantCulture, "{0}  ({1})", g.Key == "#" ? "0–9" : g.Key, g.Count()))));

        return new SplitResult<T>(folders, null);
    }

    /// <summary>
    /// Splits a folder id into its category id and the rest.
    /// </summary>
    /// <param name="idAfterPrefix">The folder id without its prefix, e.g. "12~az~S".</param>
    /// <returns>The category id and the rest.</returns>
    public static (string CategoryId, string Remainder) Parse(string idAfterPrefix)
    {
        var at = idAfterPrefix.IndexOf('~', StringComparison.Ordinal);
        return at >= 0 ? (idAfterPrefix[..at], idAfterPrefix[at..]) : (idAfterPrefix, string.Empty);
    }

    /// <summary>
    /// Gets the text a title sorts by ("The Matrix" sorts as "Matrix").
    /// </summary>
    /// <param name="name">The title.</param>
    /// <returns>The sort text.</returns>
    public static string SortKey(string name)
    {
        var trimmed = name.TrimStart();
        return trimmed.StartsWith("The ", StringComparison.OrdinalIgnoreCase) && trimmed.Length > 4 ? trimmed[4..] : trimmed;
    }

    private static string Prefix(string name)
    {
        var key = SortKey(name);
        return key.Length <= 3 ? key : key[..3];
    }

    private static ChannelItemInfo Folder(string id, string name)
    {
        return new ChannelItemInfo
        {
            Id = id,
            Name = name,
            Type = ChannelItemType.Folder,
            FolderType = ChannelFolderType.Container,
        };
    }
}
