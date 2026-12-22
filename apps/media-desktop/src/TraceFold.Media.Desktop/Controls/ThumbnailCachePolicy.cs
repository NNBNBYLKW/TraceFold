namespace TraceFold.Media.Desktop.Controls;

internal static class ThumbnailCachePolicy
{
    public static TItem[] TouchAndTrim<TItem>(
        LinkedList<TItem> items,
        TItem item,
        int maximum)
        where TItem : notnull
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximum);
        LinkedListNode<TItem>? existing = items.Find(item);
        if (existing is not null)
        {
            items.Remove(existing);
        }

        items.AddLast(item);
        var evicted = new List<TItem>();
        while (items.Count > maximum && items.First is { } first)
        {
            evicted.Add(first.Value);
            items.RemoveFirst();
        }

        return evicted.ToArray();
    }
}
