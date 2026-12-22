using TraceFold.Media.Application.Reading;

namespace TraceFold.Media.Desktop.Reading;

public readonly record struct EBookReaderPositionIdentity(
    Guid? SpaceId,
    Guid AssetId,
    EBookFormat Format,
    long Length,
    string Sha256);

public sealed class EBookReaderPositionCache
{
    public const int DefaultCapacity = 32;

    private readonly int _capacity;
    private readonly Dictionary<EBookReaderPositionIdentity, LinkedListNode<Entry>>
        _entries;
    private readonly LinkedList<Entry> _recent = new();

    public EBookReaderPositionCache(int capacity = DefaultCapacity)
    {
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity));

        _capacity = capacity;
        _entries = new Dictionary<
            EBookReaderPositionIdentity,
            LinkedListNode<Entry>>(IdentityComparer.Instance);
    }

    public int Count => _entries.Count;

    public bool TryGet(
        EBookReaderPositionIdentity identity,
        int pageCount,
        out int pageIndex)
    {
        EBookReaderPositionIdentity key = Normalize(identity);
        if (!_entries.TryGetValue(key, out LinkedListNode<Entry>? node))
        {
            pageIndex = 0;
            return false;
        }
        if (pageCount <= 0 || node.Value.PageIndex >= pageCount)
        {
            Remove(node);
            pageIndex = 0;
            return false;
        }

        _recent.Remove(node);
        _recent.AddFirst(node);
        pageIndex = node.Value.PageIndex;
        return true;
    }

    public void Record(
        EBookReaderPositionIdentity identity,
        int pageIndex,
        int pageCount)
    {
        if (pageCount <= 0 || pageIndex < 0 || pageIndex >= pageCount)
            return;

        EBookReaderPositionIdentity key = Normalize(identity);
        if (_entries.TryGetValue(key, out LinkedListNode<Entry>? existing))
        {
            existing.Value = new Entry(key, pageIndex);
            _recent.Remove(existing);
            _recent.AddFirst(existing);
            return;
        }

        LinkedListNode<Entry> node =
            _recent.AddFirst(new Entry(key, pageIndex));
        _entries.Add(key, node);
        while (_entries.Count > _capacity)
        {
            LinkedListNode<Entry>? last = _recent.Last;
            if (last is null)
                break;
            Remove(last);
        }
    }

    private void Remove(LinkedListNode<Entry> node)
    {
        _entries.Remove(node.Value.Identity);
        _recent.Remove(node);
    }

    private static EBookReaderPositionIdentity Normalize(
        EBookReaderPositionIdentity identity) =>
        identity with
        {
            Sha256 = identity.Sha256.ToUpperInvariant()
        };

    private readonly record struct Entry(
        EBookReaderPositionIdentity Identity,
        int PageIndex);

    private sealed class IdentityComparer
        : IEqualityComparer<EBookReaderPositionIdentity>
    {
        public static IdentityComparer Instance { get; } = new();

        public bool Equals(
            EBookReaderPositionIdentity left,
            EBookReaderPositionIdentity right) =>
            left.SpaceId == right.SpaceId
            && left.AssetId == right.AssetId
            && left.Format == right.Format
            && left.Length == right.Length
            && StringComparer.Ordinal.Equals(left.Sha256, right.Sha256);

        public int GetHashCode(EBookReaderPositionIdentity value) =>
            HashCode.Combine(
                value.SpaceId,
                value.AssetId,
                value.Format,
                value.Length,
                value.Sha256);
    }
}
