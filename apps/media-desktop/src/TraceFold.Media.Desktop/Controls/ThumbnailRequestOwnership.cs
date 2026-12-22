using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("TraceFold.Media.Desktop.Tests")]

namespace TraceFold.Media.Desktop.Controls;

internal static class ThumbnailRequestOwnership
{
    public static bool TryRemoveOwned<TKey, TValue>(
        Dictionary<TKey, TValue> requests,
        TKey key,
        TValue expected)
        where TKey : notnull
        where TValue : class
    {
        if (!requests.TryGetValue(key, out TValue? current)
            || !ReferenceEquals(current, expected))
        {
            return false;
        }

        return requests.Remove(key);
    }
}
