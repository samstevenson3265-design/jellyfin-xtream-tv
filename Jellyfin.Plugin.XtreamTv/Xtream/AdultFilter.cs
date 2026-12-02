using System;

namespace Jellyfin.Plugin.XtreamTv.Xtream;

/// <summary>
/// Spots adult categories by name, for the "Hide adult content" setting.
/// </summary>
public static class AdultFilter
{
    private static readonly string[] _keywords = ["adult", "xxx", "18+", "porn", "erotic"];

    /// <summary>
    /// Checks whether a category name looks like an adult category.
    /// </summary>
    /// <param name="name">The category name.</param>
    /// <returns>True if it looks adult.</returns>
    public static bool IsAdultName(string name)
    {
        foreach (var keyword in _keywords)
        {
            if (name.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
