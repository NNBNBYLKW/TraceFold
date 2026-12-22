using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace TraceFold.Media.Application.Reading;

internal static class EpubChapterTextExtractor
{
    private static readonly XNamespace XhtmlNamespace =
        "http://www.w3.org/1999/xhtml";

    private static readonly HashSet<string> SkippedElements =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "audio",
            "canvas",
            "head",
            "iframe",
            "img",
            "map",
            "math",
            "noscript",
            "object",
            "picture",
            "rp",
            "rt",
            "script",
            "source",
            "style",
            "svg",
            "template",
            "track",
            "video"
        };

    private static readonly HashSet<string> BlockElements =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "address",
            "article",
            "aside",
            "blockquote",
            "body",
            "caption",
            "dd",
            "div",
            "dl",
            "dt",
            "figcaption",
            "figure",
            "footer",
            "h1",
            "h2",
            "h3",
            "h4",
            "h5",
            "h6",
            "header",
            "hr",
            "li",
            "main",
            "nav",
            "ol",
            "p",
            "pre",
            "section",
            "table",
            "tbody",
            "td",
            "tfoot",
            "th",
            "thead",
            "tr",
            "ul"
        };

    public static EBookReaderChapterText Extract(
        ReadOnlyMemory<byte> content,
        EBookReaderSpineItem spineItem,
        int spineCount,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsXhtml(spineItem))
            return Result(
                spineItem,
                spineCount,
                EBookReaderChapterStatus.UnsupportedMediaType);
        if (!MemoryMarshal.TryGetArray(
                content,
                out ArraySegment<byte> contentSegment)
            || contentSegment.Array is null)
        {
            return Result(
                spineItem,
                spineCount,
                EBookReaderChapterStatus.InvalidContent);
        }

        try
        {
            using var source = new MemoryStream(
                contentSegment.Array,
                contentSegment.Offset,
                contentSegment.Count,
                writable: false);
            using var archive = new ZipArchive(
                source,
                ZipArchiveMode.Read,
                leaveOpen: false);
            ZipArchiveEntry[] matches = archive.Entries
                .Where(entry => StringComparer.Ordinal.Equals(
                    entry.FullName,
                    spineItem.ArchivePath))
                .Take(2)
                .ToArray();
            if (matches.Length != 1)
            {
                return Result(
                    spineItem,
                    spineCount,
                    EBookReaderChapterStatus.InvalidContent);
            }

            ZipArchiveEntry entry = matches[0];
            return ExtractEntry(
                entry,
                spineItem,
                spineCount,
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ChapterBudgetExceededException)
        {
            return Result(
                spineItem,
                spineCount,
                EBookReaderChapterStatus.BudgetExceeded);
        }
        catch (Exception error) when (
            error is InvalidDataException
                or IOException
                or XmlException
                or ArgumentException
                or NotSupportedException
                or OverflowException)
        {
            return Result(
                spineItem,
                spineCount,
                EBookReaderChapterStatus.InvalidContent);
        }
    }

    internal static EBookReaderChapterText ExtractFromOpenArchive(
        IReadOnlyDictionary<string, ZipArchiveEntry> entriesByName,
        EBookReaderSpineItem spineItem,
        int spineCount,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsXhtml(spineItem))
        {
            return Result(
                spineItem,
                spineCount,
                EBookReaderChapterStatus.UnsupportedMediaType);
        }
        if (!entriesByName.TryGetValue(
                spineItem.ArchivePath,
                out ZipArchiveEntry? entry)
            || entry.FullName != spineItem.ArchivePath)
        {
            return Result(
                spineItem,
                spineCount,
                EBookReaderChapterStatus.InvalidContent);
        }

        try
        {
            return ExtractEntry(
                entry,
                spineItem,
                spineCount,
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ChapterBudgetExceededException)
        {
            return Result(
                spineItem,
                spineCount,
                EBookReaderChapterStatus.BudgetExceeded);
        }
        catch (Exception error) when (
            error is InvalidDataException
                or IOException
                or XmlException
                or ArgumentException
                or NotSupportedException
                or OverflowException)
        {
            return Result(
                spineItem,
                spineCount,
                EBookReaderChapterStatus.InvalidContent);
        }
    }

    private static EBookReaderChapterText ExtractEntry(
        ZipArchiveEntry entry,
        EBookReaderSpineItem spineItem,
        int spineCount,
        CancellationToken cancellationToken)
    {
        if (entry.Length <= 0)
        {
            return Result(
                spineItem,
                spineCount,
                EBookReaderChapterStatus.InvalidContent);
        }
        if (entry.Length > EBookReaderLimits.MaximumChapterBytes)
        {
            return Result(
                spineItem,
                spineCount,
                EBookReaderChapterStatus.BudgetExceeded);
        }

        byte[] chapterBytes = ReadEntryBounded(
            entry,
            cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        ValidateXmlBounds(chapterBytes, cancellationToken);
        XDocument document = LoadDocument(
            chapterBytes,
            cancellationToken);
        XElement? root = document.Root;
        if (root?.Name != XhtmlNamespace + "html")
        {
            return Result(
                spineItem,
                spineCount,
                EBookReaderChapterStatus.InvalidContent);
        }

        XElement[] bodies = root
            .Elements(XhtmlNamespace + "body")
            .ToArray();
        if (bodies.Length != 1)
        {
            return Result(
                spineItem,
                spineCount,
                EBookReaderChapterStatus.InvalidContent);
        }
        if (IsHidden(root) || IsHidden(bodies[0]))
        {
            return Result(
                spineItem,
                spineCount,
                EBookReaderChapterStatus.NoReadableText);
        }
        HashSet<string> uniqueIds = root
            .DescendantsAndSelf()
            .Select(element => (string?)element.Attribute("id"))
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id!)
            .GroupBy(id => id, StringComparer.Ordinal)
            .Where(group => group.Count() == 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.Ordinal);
        var renderer = new VisibleTextRenderer(
            cancellationToken,
            uniqueIds);
        renderer.Render(bodies[0], depth: 0, insideBody: true);
        string text = renderer.Complete();
        cancellationToken.ThrowIfCancellationRequested();
        return new EBookReaderChapterText(
            spineItem.SpineIndex0,
            spineCount,
            spineItem.IdRef,
            spineItem.ArchivePath,
            spineItem.MediaType,
            text,
            renderer.Heading,
            text.Length == 0
                ? EBookReaderChapterStatus.NoReadableText
                : EBookReaderChapterStatus.Readable)
        {
            Anchors = renderer.Anchors
        };
    }

    private static bool IsXhtml(EBookReaderSpineItem spineItem) =>
        StringComparer.OrdinalIgnoreCase.Equals(
            spineItem.MediaType,
            "application/xhtml+xml");

    private static byte[] ReadEntryBounded(
        ZipArchiveEntry entry,
        CancellationToken cancellationToken)
    {
        var bytes = GC.AllocateUninitializedArray<byte>(
            checked((int)entry.Length));
        using Stream stream = entry.Open();
        int total = 0;
        while (total < bytes.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = stream.Read(bytes.AsSpan(total));
            if (read == 0)
                throw new InvalidDataException();
            total += read;
        }
        if (stream.ReadByte() >= 0)
            throw new InvalidDataException();
        return bytes;
    }

    private static void ValidateXmlBounds(
        byte[] chapterBytes,
        CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(
            chapterBytes,
            writable: false);
        using XmlReader reader = XmlReader.Create(
            stream,
            CreateXmlSettings());
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.Depth
                > EBookReaderLimits.MaximumChapterXmlDepth)
            {
                throw new ChapterBudgetExceededException();
            }
        }
    }

    private static XDocument LoadDocument(
        byte[] chapterBytes,
        CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(
            chapterBytes,
            writable: false);
        using XmlReader reader = XmlReader.Create(
            stream,
            CreateXmlSettings());
        XDocument document = XDocument.Load(
            reader,
            LoadOptions.PreserveWhitespace);
        cancellationToken.ThrowIfCancellationRequested();
        return document;
    }

    private static XmlReaderSettings CreateXmlSettings() =>
        new()
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersInDocument =
                EBookReaderLimits.MaximumChapterBytes,
            MaxCharactersFromEntities = 0
        };

    private static EBookReaderChapterText Result(
        EBookReaderSpineItem spineItem,
        int spineCount,
        EBookReaderChapterStatus status) =>
        new(
            spineItem.SpineIndex0,
            spineCount,
            spineItem.IdRef,
            spineItem.ArchivePath,
            spineItem.MediaType,
            string.Empty,
            null,
            status);

    private static bool IsHidden(XElement element)
    {
        if (element.Attribute("hidden") is not null
            || StringComparer.OrdinalIgnoreCase.Equals(
                (string?)element.Attribute("aria-hidden"),
                "true"))
        {
            return true;
        }
        string? style = (string?)element.Attribute("style");
        if (style is null)
            return false;
        string compact = string.Concat(
            style.Where(value => !char.IsWhiteSpace(value)));
        return compact.Contains(
                "display:none",
                StringComparison.OrdinalIgnoreCase)
            || compact.Contains(
                "visibility:hidden",
                StringComparison.OrdinalIgnoreCase);
    }

    private sealed class VisibleTextRenderer(
        CancellationToken cancellationToken,
        IReadOnlySet<string> uniqueIds)
    {
        private readonly StringBuilder _block = new();
        private readonly List<string> _blocks = [];
        private readonly List<EBookReaderChapterTextAnchor> _anchors = [];
        private readonly List<int> _pendingTrimAnchorIndices = [];
        private readonly List<AnchorFrame> _activeAnchors = [];
        private bool _pendingSpace;
        private int _preserveWhitespaceDepth = -1;
        private bool _currentBlockIsHeading;
        private int _flushedTextLength;

        public string? Heading { get; private set; }

        public IReadOnlyList<EBookReaderChapterTextAnchor> Anchors =>
            _anchors.ToArray();

        public void Render(
            XElement element,
            int depth,
            bool insideBody)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (depth > EBookReaderLimits.MaximumChapterXmlDepth)
                throw new ChapterBudgetExceededException();
            if (!insideBody)
                return;

            string name = element.Name.LocalName;
            if (element.Name.Namespace != XhtmlNamespace)
                return;
            if (SkippedElements.Contains(name) || IsHidden(element))
                return;
            if (name.Equals("br", StringComparison.OrdinalIgnoreCase))
            {
                AppendLineBreak();
                return;
            }

            bool isBlock = BlockElements.Contains(name);
            bool isHeading = name is
                "h1" or "h2" or "h3" or "h4" or "h5" or "h6";
            bool isPre = name.Equals(
                "pre",
                StringComparison.OrdinalIgnoreCase);
            if (isBlock)
                FlushBlock();
            if (isHeading)
                _currentBlockIsHeading = true;
            int previousPreserveDepth = _preserveWhitespaceDepth;
            if (isPre)
                _preserveWhitespaceDepth = depth;
            AnchorFrame? anchorFrame = null;
            string? id = (string?)element.Attribute("id");
            if (!string.IsNullOrWhiteSpace(id)
                && uniqueIds.Contains(id))
            {
                anchorFrame = new AnchorFrame(id);
                _activeAnchors.Add(anchorFrame);
            }

            foreach (XNode node in element.Nodes())
            {
                cancellationToken.ThrowIfCancellationRequested();
                switch (node)
                {
                    case XText text:
                        AppendText(text.Value);
                        break;
                    case XElement child:
                        Render(child, depth + 1, insideBody: true);
                        break;
                }
            }

            if (anchorFrame is not null)
            {
                RecordAnchorEnd(anchorFrame);
                _activeAnchors.RemoveAt(_activeAnchors.Count - 1);
                if (anchorFrame.Start is int start
                    && anchorFrame.End is int end
                    && end > start)
                {
                    _pendingTrimAnchorIndices.Add(_anchors.Count);
                    _anchors.Add(new EBookReaderChapterTextAnchor(
                        anchorFrame.Id,
                        start,
                        end - start));
                }
            }
            _preserveWhitespaceDepth = previousPreserveDepth;
            if (isBlock)
                FlushBlock();
        }

        public string Complete()
        {
            FlushBlock();
            return string.Join("\n\n", _blocks);
        }

        private void AppendText(string value)
        {
            if (value.Length == 0)
                return;
            if (_preserveWhitespaceDepth >= 0)
            {
                string normalized = value
                    .Replace("\r\n", "\n", StringComparison.Ordinal)
                    .Replace('\r', '\n');
                foreach (char current in normalized)
                {
                    EnsureOutputCapacity(1);
                    if (!char.IsWhiteSpace(current))
                        RecordAnchorStart();
                    _block.Append(current);
                }
                _pendingSpace = false;
                return;
            }

            bool pendingSpace = _pendingSpace;
            foreach (char current in value)
            {
                if (char.IsWhiteSpace(current))
                {
                    pendingSpace = _block.Length > 0;
                    continue;
                }

                bool appendSeparator = pendingSpace
                    && _block.Length > 0
                    && _block[^1] is not (' ' or '\n');
                EnsureOutputCapacity(1 + (appendSeparator ? 1 : 0));
                if (appendSeparator)
                {
                    _block.Append(' ');
                }
                RecordAnchorStart();
                _block.Append(current);
                pendingSpace = false;
            }
            _pendingSpace = pendingSpace;
        }

        private void AppendLineBreak()
        {
            if (_block.Length > 0 && _block[^1] != '\n')
            {
                EnsureOutputCapacity(1);
                _block.Append('\n');
            }
            _pendingSpace = false;
        }

        private void FlushBlock()
        {
            string raw = _block.ToString();
            int leadingTrim = raw.Length - raw.TrimStart().Length;
            string value = raw.Trim();
            _block.Clear();
            _pendingSpace = false;
            if (value.Length == 0)
            {
                _currentBlockIsHeading = false;
                ClearAnchorPositionsInEmptyBlock();
                return;
            }

            int separatorLength = _blocks.Count > 0 ? 2 : 0;
            int blockStart = _flushedTextLength + separatorLength;
            AdjustAnchorsForTrim(
                blockStart,
                raw.Length,
                leadingTrim,
                value.Length);
            long finalLength = (long)_flushedTextLength
                + separatorLength
                + value.Length;
            if (finalLength
                > EBookReaderLimits.MaximumChapterTextCharacters)
            {
                throw new ChapterBudgetExceededException();
            }
            _blocks.Add(value);
            _flushedTextLength = checked(
                _flushedTextLength
                + separatorLength
                + value.Length);
            if (_currentBlockIsHeading && Heading is null)
                Heading = value;
            _currentBlockIsHeading = false;
        }

        private void EnsureOutputCapacity(int additional)
        {
            long current = _flushedTextLength
                + _block.Length
                + additional;
            if (current
                > EBookReaderLimits.MaximumChapterTextCharacters)
            {
                throw new ChapterBudgetExceededException();
            }
        }

        private void RecordAnchorStart()
        {
            if (_activeAnchors.Count == 0)
                return;
            int position = CurrentTextPosition();
            foreach (AnchorFrame anchor in _activeAnchors)
            {
                anchor.Start ??= position;
            }
        }

        private void RecordAnchorEnd(AnchorFrame anchor)
        {
            if (anchor.Start is not null)
                anchor.End = CurrentTextPosition();
        }

        private int CurrentTextPosition() =>
            _flushedTextLength
            + (_blocks.Count > 0 ? 2 : 0)
            + _block.Length;

        private void AdjustAnchorsForTrim(
            int blockStart,
            int rawLength,
            int leadingTrim,
            int finalLength)
        {
            int blockEnd = blockStart + rawLength;
            for (int pendingIndex = _pendingTrimAnchorIndices.Count - 1;
                 pendingIndex >= 0;
                 pendingIndex -= 1)
            {
                int index = _pendingTrimAnchorIndices[pendingIndex];
                EBookReaderChapterTextAnchor anchor = _anchors[index];
                int start = AdjustPosition(
                        anchor.Start,
                        blockStart,
                        blockEnd,
                        leadingTrim,
                        finalLength)
                    ?? anchor.Start;
                int end = AdjustPosition(
                        anchor.Start + anchor.Length,
                        blockStart,
                        blockEnd,
                        leadingTrim,
                        finalLength)
                    ?? anchor.Start + anchor.Length;
                if (end <= start)
                {
                    _anchors.RemoveAt(index);
                    continue;
                }
                if (start != anchor.Start
                    || end != anchor.Start + anchor.Length)
                {
                    _anchors[index] = new EBookReaderChapterTextAnchor(
                        anchor.Id,
                        start,
                        end - start);
                }
            }
            _pendingTrimAnchorIndices.Clear();

            foreach (AnchorFrame anchor in _activeAnchors)
            {
                if (anchor.Start is int start)
                {
                    int? adjustedStart = AdjustPosition(
                        start,
                        blockStart,
                        blockEnd,
                        leadingTrim,
                        finalLength);
                    if (adjustedStart is null)
                        anchor.Start = null;
                    else if (adjustedStart != start)
                        anchor.Start = adjustedStart;
                }
                if (anchor.End is int end)
                {
                    int? adjustedEnd = AdjustPosition(
                        end,
                        blockStart,
                        blockEnd,
                        leadingTrim,
                        finalLength);
                    if (adjustedEnd is null)
                        anchor.End = null;
                    else if (adjustedEnd != end)
                        anchor.End = adjustedEnd;
                }
            }
        }

        private void ClearAnchorPositionsInEmptyBlock()
        {
            if (_activeAnchors.Count == 0)
                return;
            int blockStart = _flushedTextLength
                + (_blocks.Count > 0 ? 2 : 0);
            foreach (AnchorFrame anchor in _activeAnchors)
            {
                if (anchor.Start == blockStart)
                    anchor.Start = null;
                if (anchor.End == blockStart)
                    anchor.End = null;
            }
        }

        private static int? AdjustPosition(
            int position,
            int blockStart,
            int blockEnd,
            int leadingTrim,
            int finalLength)
        {
            if (position < blockStart || position > blockEnd)
                return position;
            int relative = position - blockStart;
            if (relative > leadingTrim + finalLength)
                return null;
            int adjusted = Math.Clamp(
                relative - leadingTrim,
                0,
                finalLength);
            return blockStart + adjusted;
        }

        private sealed class AnchorFrame(string id)
        {
            public string Id { get; } = id;

            public int? Start { get; set; }

            public int? End { get; set; }
        }

    }

    private sealed class ChapterBudgetExceededException : Exception
    {
    }
}
