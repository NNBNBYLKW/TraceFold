using System.Text;

namespace TraceFold.Media.Application.Comics;

/// <summary>Culture-independent ASCII numeric runs, no integer parsing or current-culture fallback.</summary>
public sealed class ComicNaturalOrder : IComparer<string>
{
    public static ComicNaturalOrder Instance { get; } = new();
    public int Compare(string? left, string? right)
    {
        if (ReferenceEquals(left, right)) return 0;
        if (left is null) return -1;
        if (right is null) return 1;
        int l = 0, r = 0;
        while (l < left.Length && r < right.Length)
        {
            if (char.IsAsciiDigit(left[l]) && char.IsAsciiDigit(right[r]))
            {
                int lEnd = l, rEnd = r;
                while (lEnd < left.Length && char.IsAsciiDigit(left[lEnd])) lEnd++;
                while (rEnd < right.Length && char.IsAsciiDigit(right[rEnd])) rEnd++;
                int lValue = l, rValue = r;
                while (lValue < lEnd && left[lValue] == '0') lValue++;
                while (rValue < rEnd && right[rValue] == '0') rValue++;
                int result = (lEnd - lValue).CompareTo(rEnd - rValue);
                if (result == 0) result = left.AsSpan(lValue, lEnd - lValue)
                    .SequenceCompareTo(right.AsSpan(rValue, rEnd - rValue));
                if (result == 0) result = (lEnd - l).CompareTo(rEnd - r);
                if (result != 0) return result;
                l = lEnd; r = rEnd;
            }
            else
            {
                int result = char.ToUpperInvariant(left[l]).CompareTo(char.ToUpperInvariant(right[r]));
                if (result != 0) return result;
                l++; r++;
            }
        }
        int remaining = (left.Length - l).CompareTo(right.Length - r);
        return remaining != 0 ? remaining : StringComparer.Ordinal.Compare(left, right);
    }

    public static Guid[] PageIds(IEnumerable<ComicPageManifest> pages) => pages
        .Select(page => (Page: page, Key: page.EntryName.Normalize(NormalizationForm.FormC)))
        .OrderBy(item => item.Key, Instance).ThenBy(item => item.Page.EntryIndex)
        .Select(item => item.Page.PageId).ToArray();
}
