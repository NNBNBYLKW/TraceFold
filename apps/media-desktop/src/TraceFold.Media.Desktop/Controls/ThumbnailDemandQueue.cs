namespace TraceFold.Media.Desktop.Controls;

internal sealed class ThumbnailDemandQueue<TItem>
    where TItem : notnull
{
    private readonly HashSet<TItem> _deferred = [];

    public int Count => _deferred.Count;

    public void Defer(TItem item)
    {
        _deferred.Add(item);
    }

    public void Served(TItem item)
    {
        _deferred.Remove(item);
    }

    public void Clear()
    {
        _deferred.Clear();
    }

    public TItem[] Snapshot(Func<TItem, bool> isStillDemanded)
    {
        var missing = new List<TItem>();
        foreach (TItem item in _deferred)
        {
            if (!isStillDemanded(item))
            {
                missing.Add(item);
            }
        }

        foreach (TItem item in missing)
        {
            _deferred.Remove(item);
        }

        return _deferred.ToArray();
    }
}
