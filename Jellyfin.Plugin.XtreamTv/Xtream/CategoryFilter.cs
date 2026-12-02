using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Jellyfin.Plugin.XtreamTv.Configuration;

namespace Jellyfin.Plugin.XtreamTv.Xtream;

/// <summary>
/// Which kind of categories a filter applies to.
/// </summary>
public enum CategoryKind
{
    /// <summary>Live TV.</summary>
    Live,

    /// <summary>Films.</summary>
    Vod,

    /// <summary>Series.</summary>
    Series,
}

/// <summary>
/// Decides which categories are shown, from the settings page choices and the adult filter.
/// </summary>
public sealed class CategoryFilter
{
    private readonly HashSet<string> _hidden;
    private readonly bool _hideAdult;

    private CategoryFilter(IEnumerable<string> hidden, bool hideAdult)
    {
        _hidden = new HashSet<string>(hidden, StringComparer.Ordinal);
        _hideAdult = hideAdult;
    }

    /// <summary>
    /// Builds the filter for one kind of category from the settings.
    /// </summary>
    /// <param name="config">The plugin settings.</param>
    /// <param name="kind">Live or films.</param>
    /// <returns>The filter.</returns>
    public static CategoryFilter For(PluginConfiguration? config, CategoryKind kind)
    {
        var hidden = kind switch
        {
            CategoryKind.Live => config?.HiddenLiveCategories,
            CategoryKind.Vod => config?.HiddenVodCategories,
            _ => config?.HiddenSeriesCategories,
        };
        return new CategoryFilter(hidden ?? [], config?.HideAdultContent ?? true);
    }

    /// <summary>
    /// Gets a short code that changes whenever the filter changes, so Jellyfin refreshes its cached lists.
    /// </summary>
    /// <returns>The code.</returns>
    public string Version()
    {
        var text = _hideAdult + "|" + string.Join(",", _hidden.OrderBy(x => x, StringComparer.Ordinal));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash, 0, 6);
    }

    /// <summary>
    /// Checks whether a category should be shown.
    /// </summary>
    /// <param name="category">The category.</param>
    /// <returns>True to show it.</returns>
    public bool Shows(XtreamCategory category)
    {
        if (_hidden.Contains(category.Id))
        {
            return false;
        }

        return !_hideAdult || !AdultFilter.IsAdultName(category.Name);
    }

    /// <summary>
    /// Checks whether an individual item should be shown, given the adult filter.
    /// </summary>
    /// <param name="name">The item name.</param>
    /// <param name="isAdult">Whether the provider marks it as adult.</param>
    /// <returns>True to show it.</returns>
    public bool ShowsItem(string name, bool isAdult)
    {
        return !_hideAdult || (!isAdult && !AdultFilter.IsAdultName(name));
    }
}
