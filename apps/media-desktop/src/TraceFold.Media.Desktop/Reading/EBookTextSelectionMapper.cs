using System.Text;

namespace TraceFold.Media.Desktop.Reading;

internal static class EBookTextSelectionMapper
{
    public static bool TryMapVerifiedSelection(
        string displayedText,
        int displayedStart0,
        int displayedLength,
        string selectedText,
        string publishedText,
        out int publishedStart0,
        out int publishedLength)
    {
        publishedStart0 = 0;
        publishedLength = 0;
        if (displayedText is null
            || selectedText is null
            || publishedText is null
            || displayedStart0 < 0
            || displayedLength <= 0
            || displayedStart0 > displayedText.Length - displayedLength
            || !StringComparer.Ordinal.Equals(
                selectedText,
                displayedText.Substring(
                    displayedStart0,
                    displayedLength)))
        {
            return false;
        }

        return TryMapRange(
            displayedText,
            displayedStart0,
            displayedLength,
            publishedText,
            out publishedStart0,
            out publishedLength);
    }

    public static bool TryMapRange(
        string sourceText,
        int sourceStart0,
        int sourceLength,
        string targetText,
        out int targetStart0,
        out int targetLength)
    {
        targetStart0 = 0;
        targetLength = 0;
        if (sourceText is null
            || targetText is null
            || sourceStart0 < 0
            || sourceLength <= 0
            || sourceStart0 > sourceText.Length - sourceLength)
        {
            return false;
        }
        int sourceEnd = sourceStart0 + sourceLength;
        if (StringComparer.Ordinal.Equals(sourceText, targetText))
        {
            targetStart0 = sourceStart0;
            targetLength = sourceLength;
            return true;
        }

        MappedText source = CreateMappedText(sourceText);
        MappedText target = CreateMappedText(targetText);
        if (!StringComparer.Ordinal.Equals(
                source.Normalized,
                target.Normalized))
        {
            return false;
        }

        if (!source.TryGetNormalizedBoundary(
                sourceStart0,
                out int normalizedStart)
            || !source.TryGetNormalizedBoundary(
                sourceEnd,
                out int normalizedEnd)
            || normalizedEnd <= normalizedStart)
        {
            return false;
        }
        return target.TryGetOriginalStart(
                normalizedStart,
                out targetStart0)
            && target.TryGetOriginalEnd(
                normalizedEnd,
                out int targetEnd)
            && targetEnd > targetStart0
            && (targetLength = targetEnd - targetStart0) > 0;
    }

    private static MappedText CreateMappedText(string text)
    {
        var normalized = new StringBuilder(text.Length);
        int[] normalizedAtOriginalBoundary =
            new int[text.Length + 1];
        int[] originalStartAtNormalized = new int[text.Length + 1];
        int[] originalEndAtNormalizedEnd =
            new int[text.Length + 2];
        Array.Fill(originalStartAtNormalized, -1);
        Array.Fill(originalEndAtNormalizedEnd, -1);
        Array.Fill(normalizedAtOriginalBoundary, -1);

        int normalizedIndex = 0;
        originalStartAtNormalized[0] = 0;
        originalEndAtNormalizedEnd[0] = 0;
        normalizedAtOriginalBoundary[0] = 0;
        for (int index = 0; index < text.Length;)
        {
            int originalEnd;
            if (text[index] == '\r')
            {
                originalEnd = index + 1 < text.Length
                    && text[index + 1] == '\n'
                    ? index + 2
                    : index + 1;
                normalized.Append('\n');
            }
            else
            {
                originalEnd = index + 1;
                normalized.Append(text[index]);
            }
            normalizedIndex += 1;
            originalStartAtNormalized[normalizedIndex] = originalEnd;
            originalEndAtNormalizedEnd[normalizedIndex] = originalEnd;
            normalizedAtOriginalBoundary[originalEnd] =
                normalizedIndex;
            index = originalEnd;
        }

        return new MappedText(
            normalized.ToString(),
            normalizedAtOriginalBoundary,
            originalStartAtNormalized,
            originalEndAtNormalizedEnd,
            text.Length);
    }

    private sealed class MappedText(
        string normalized,
        int[] normalizedAtOriginalBoundary,
        int[] originalStartAtNormalized,
        int[] originalEndAtNormalizedEnd,
        int originalLength)
    {
        public string Normalized { get; } = normalized;

        public bool TryGetNormalizedBoundary(
            int originalBoundary,
            out int normalizedBoundary)
        {
            normalizedBoundary = -1;
            if (originalBoundary < 0
                || originalBoundary > originalLength)
            {
                return false;
            }
            normalizedBoundary =
                normalizedAtOriginalBoundary[originalBoundary];
            return normalizedBoundary >= 0;
        }

        public bool TryGetOriginalStart(
            int normalizedBoundary,
            out int originalStart)
        {
            if (normalizedBoundary < 0
                || normalizedBoundary
                    >= originalStartAtNormalized.Length
                || originalStartAtNormalized[normalizedBoundary] < 0)
            {
                originalStart = 0;
                return false;
            }
            originalStart =
                originalStartAtNormalized[normalizedBoundary];
            return true;
        }

        public bool TryGetOriginalEnd(
            int normalizedBoundary,
            out int originalEnd)
        {
            if (normalizedBoundary < 0
                || normalizedBoundary
                    >= originalEndAtNormalizedEnd.Length
                || originalEndAtNormalizedEnd[normalizedBoundary] < 0)
            {
                originalEnd = 0;
                return false;
            }
            originalEnd =
                originalEndAtNormalizedEnd[normalizedBoundary];
            return true;
        }
    }
}
