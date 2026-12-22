using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace TraceFold.Media.Application.Reading;

internal static class EpubPackageValidator
{
    private const int MaximumEntries = 8192;
    private const int MaximumManifestItems = 4096;
    private const int MaximumSpineItems = 512;
    private const int MaximumTocItems = 2048;
    private const int MaximumTocDepth = 16;
    private const int MaximumTocLabelLength = 512;
    private const int MaximumTocFragmentLength = 512;
    private const int MaximumPackageXmlBytes = 2 * 1024 * 1024;
    private const int MimetypeLength = 20;
    private const int MimetypeNameLength = 8;
    private static ReadOnlySpan<byte> Mimetype =>
        "application/epub+zip"u8;
    private static ReadOnlySpan<byte> MimetypeName => "mimetype"u8;
    private static readonly XNamespace ContainerNamespace =
        "urn:oasis:names:tc:opendocument:xmlns:container";
    private static readonly XNamespace PackageNamespace =
        "http://www.idpf.org/2007/opf";
    private static readonly XNamespace EpubNamespace =
        "http://www.idpf.org/2007/ops";
    private static readonly XNamespace XhtmlNamespace =
        "http://www.w3.org/1999/xhtml";
    private static readonly XNamespace NcxNamespace =
        "http://www.daisy.org/z3986/2005/ncx/";

    public static EpubPackageValidationResult Validate(
        byte[] content,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (!HasCanonicalMimetype(content)
                || !HasCanonicalMimetypeCentralDirectory(content))
                throw InvalidContent();

            using var stream = new MemoryStream(
                content,
                writable: false);
            using var archive = new ZipArchive(
                stream,
                ZipArchiveMode.Read,
                leaveOpen: false);
            if (archive.Entries.Count is 0 or > MaximumEntries)
                throw InvalidContent();
            var entriesByName = new Dictionary<string, ZipArchiveEntry>(
                StringComparer.Ordinal);
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!entriesByName.TryAdd(entry.FullName, entry))
                    throw InvalidContent();
            }
            ZipArchiveEntry mimetypeEntry =
                RequireUnique(entriesByName, "mimetype");
            if (mimetypeEntry.Length != MimetypeLength
                || !ReadBoundedEntry(
                    mimetypeEntry,
                    MimetypeLength,
                    cancellationToken).AsSpan()
                    .SequenceEqual(Mimetype))
            {
                throw InvalidContent();
            }
            if (entriesByName.ContainsKey("META-INF/encryption.xml")
                || entriesByName.ContainsKey("META-INF/rights.xml"))
            {
                throw InvalidContent();
            }

            ZipArchiveEntry containerEntry =
                RequireUnique(entriesByName, "META-INF/container.xml");
            XDocument container = ReadXml(
                containerEntry,
                cancellationToken);
            if (container.Root?.Name
                    != ContainerNamespace + "container")
            {
                throw InvalidContent();
            }
            XElement[] rootFiles = container.Root
                .Descendants(ContainerNamespace + "rootfile")
                .ToArray();
            if (rootFiles.Length != 1
                || !StringComparer.OrdinalIgnoreCase.Equals(
                    (string?)rootFiles[0].Attribute("media-type"),
                    "application/oebps-package+xml"))
            {
                throw InvalidContent();
            }
            string opfPath = ResolveArchivePath(
                null,
                (string?)rootFiles[0].Attribute("full-path"));
            ZipArchiveEntry opfEntry = RequireUnique(
                entriesByName,
                opfPath);
            XDocument package = ReadXml(
                opfEntry,
                cancellationToken);
            if (package.Root?.Name != PackageNamespace + "package")
                throw InvalidContent();
            XElement[] manifests = package.Root
                .Elements(PackageNamespace + "manifest")
                .ToArray();
            XElement[] spines = package.Root
                .Elements(PackageNamespace + "spine")
                .ToArray();
            if (manifests.Length != 1 || spines.Length != 1)
                throw InvalidContent();

            XElement[] manifestItems = manifests[0]
                .Elements(PackageNamespace + "item")
                .ToArray();
            if (manifestItems.Length is 0 or > MaximumManifestItems)
                throw InvalidContent();
            string opfDirectory = ArchiveDirectory(opfPath);
            var byId = new Dictionary<string, ManifestItem>(
                StringComparer.Ordinal);
            foreach (XElement item in manifestItems)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string? id = (string?)item.Attribute("id");
                string? mediaType = (string?)item.Attribute("media-type");
                string path = ResolveArchivePath(
                    opfDirectory,
                    (string?)item.Attribute("href"));
                if (string.IsNullOrWhiteSpace(id)
                    || string.IsNullOrWhiteSpace(mediaType)
                    || byId.ContainsKey(id))
                {
                    throw InvalidContent();
                }
                ZipArchiveEntry entry = RequireUnique(
                    entriesByName,
                    path);
                if (entry.Length < 0)
                    throw InvalidContent();
                byId.Add(
                    id,
                    new ManifestItem(
                        id,
                        path,
                        mediaType,
                        (string?)item.Attribute("properties")));
            }

            XElement[] itemRefs = spines[0]
                .Elements(PackageNamespace + "itemref")
                .ToArray();
            if (itemRefs.Length is 0 or > MaximumSpineItems)
                throw InvalidContent();
            var spine = new List<EBookReaderSpineItem>(
                itemRefs.Length);
            var seenIdRefs = new HashSet<string>(StringComparer.Ordinal);
            for (int index = 0; index < itemRefs.Length; index += 1)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string? idRef =
                    (string?)itemRefs[index].Attribute("idref");
                if (string.IsNullOrWhiteSpace(idRef)
                    || !seenIdRefs.Add(idRef)
                    || !byId.TryGetValue(idRef, out ManifestItem? item)
                    || !IsSupportedContentDocument(item.MediaType))
                {
                    throw InvalidContent();
                }
                ZipArchiveEntry entry =
                    RequireUnique(entriesByName, item.Path);
                if (entry.Length <= 0)
                    throw InvalidContent();
                EnsureEntryReadable(
                    entry,
                    cancellationToken);
                spine.Add(new EBookReaderSpineItem(
                    index,
                    item.Id,
                    item.Path,
                    item.MediaType));
            }

            EBookReaderTableOfContents tableOfContents =
                ReadTableOfContents(
                    entriesByName,
                    byId,
                    spine,
                    (string?)spines[0].Attribute("toc"),
                    cancellationToken);
            return new EpubPackageValidationResult(
                spine.AsReadOnly(),
                tableOfContents);
        }
        catch (EBookReaderException)
        {
            throw;
        }
        catch (Exception error) when (
            error is InvalidDataException
                or IOException
                or XmlException
                or ArgumentException
                or FormatException
                or OverflowException)
        {
            throw new EBookReaderException(
                "ebook.reader.invalid_content",
                error);
        }
    }

    private static EBookReaderTableOfContents ReadTableOfContents(
        IReadOnlyDictionary<string, ZipArchiveEntry> entriesByName,
        IReadOnlyDictionary<string, ManifestItem> manifestById,
        IReadOnlyList<EBookReaderSpineItem> spine,
        string? spineTocIdRef,
        CancellationToken cancellationToken)
    {
        ManifestItem[] navigationItems = manifestById.Values
            .Where(item => HasProperty(item.Properties, "nav"))
            .ToArray();
        if (navigationItems.Length == 0)
        {
            return ReadNcxTableOfContents(
                entriesByName,
                manifestById,
                spine,
                spineTocIdRef,
                cancellationToken);
        }
        if (navigationItems.Length != 1)
        {
            return EBookReaderTableOfContents.Empty(
                EBookReaderTableOfContentsStatus.Invalid);
        }

        ManifestItem navigation = navigationItems[0];
        if (!StringComparer.OrdinalIgnoreCase.Equals(
                navigation.MediaType,
                "application/xhtml+xml"))
        {
            return EBookReaderTableOfContents.Empty(
                EBookReaderTableOfContentsStatus.Invalid);
        }

        try
        {
            ZipArchiveEntry navigationEntry = RequireUnique(
                entriesByName,
                navigation.Path);
            XDocument document = ReadXml(
                navigationEntry,
                cancellationToken);
            if (document.Root?.Name
                    != XhtmlNamespace + "html")
            {
                return EBookReaderTableOfContents.Empty(
                    EBookReaderTableOfContentsStatus.Invalid);
            }
            XElement[] bodies = document.Root
                .Elements(XhtmlNamespace + "body")
                .ToArray();
            if (bodies.Length != 1)
            {
                return EBookReaderTableOfContents.Empty(
                    EBookReaderTableOfContentsStatus.Invalid);
            }
            XElement[] tocNavigationElements = bodies[0]
                .Descendants(XhtmlNamespace + "nav")
                .Where(IsTocNavigation)
                .ToArray();
            if (tocNavigationElements.Length != 1)
            {
                return EBookReaderTableOfContents.Empty(
                    EBookReaderTableOfContentsStatus.Invalid);
            }

            XElement[] rootLists = tocNavigationElements[0]
                .Descendants(XhtmlNamespace + "ol")
                .Where(list => !list.Ancestors(
                    XhtmlNamespace + "ol").Any())
                .ToArray();
            if (rootLists.Length != 1)
            {
                return EBookReaderTableOfContents.Empty(
                    EBookReaderTableOfContentsStatus.Invalid);
            }

            Dictionary<string, EBookReaderSpineItem> spineByPath =
                BuildUnambiguousSpinePathMap(spine);
            var items = new List<EBookReaderTocItem>();
            int visitedEntries = 0;
            ReadNavigationList(
                rootLists[0],
                depth: 0,
                ArchiveDirectory(navigation.Path),
                navigation.Path,
                spineByPath,
                items,
                ref visitedEntries,
                cancellationToken);
            return items.Count == 0
                ? EBookReaderTableOfContents.Empty(
                    EBookReaderTableOfContentsStatus.NoSupportedTargets)
                : new EBookReaderTableOfContents(
                    EBookReaderTableOfContentsStatus.Available,
                    items);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error) when (
            error is EBookReaderException
                or InvalidDataException
                or IOException
                or XmlException
                or ArgumentException
                or FormatException
                or OverflowException)
        {
            return EBookReaderTableOfContents.Empty(
                EBookReaderTableOfContentsStatus.Invalid);
        }
    }

    private static EBookReaderTableOfContents ReadNcxTableOfContents(
        IReadOnlyDictionary<string, ZipArchiveEntry> entriesByName,
        IReadOnlyDictionary<string, ManifestItem> manifestById,
        IReadOnlyList<EBookReaderSpineItem> spine,
        string? spineTocIdRef,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(spineTocIdRef))
        {
            return EBookReaderTableOfContents.Empty(
                EBookReaderTableOfContentsStatus.Missing);
        }
        if (!manifestById.TryGetValue(
                spineTocIdRef,
                out ManifestItem? ncx)
            || !StringComparer.OrdinalIgnoreCase.Equals(
                ncx.MediaType,
                "application/x-dtbncx+xml"))
        {
            return EBookReaderTableOfContents.Empty(
                EBookReaderTableOfContentsStatus.Invalid);
        }

        try
        {
            ZipArchiveEntry ncxEntry = RequireUnique(
                entriesByName,
                ncx.Path);
            XDocument document = ReadXmlAllowingDoctype(
                ncxEntry,
                cancellationToken);
            if (document.Root?.Name != NcxNamespace + "ncx")
            {
                return EBookReaderTableOfContents.Empty(
                    EBookReaderTableOfContentsStatus.Invalid);
            }
            XElement[] navMaps = document.Root
                .Elements(NcxNamespace + "navMap")
                .ToArray();
            if (navMaps.Length != 1)
            {
                return EBookReaderTableOfContents.Empty(
                    EBookReaderTableOfContentsStatus.Invalid);
            }

            Dictionary<string, EBookReaderSpineItem> spineByPath =
                BuildUnambiguousSpinePathMap(spine);
            var items = new List<EBookReaderTocItem>();
            int visitedEntries = 0;
            ReadNcxNavigationPoints(
                navMaps[0].Elements(NcxNamespace + "navPoint"),
                depth: 0,
                ArchiveDirectory(ncx.Path),
                ncx.Path,
                spineByPath,
                items,
                ref visitedEntries,
                cancellationToken);
            return items.Count == 0
                ? EBookReaderTableOfContents.Empty(
                    EBookReaderTableOfContentsStatus.NoSupportedTargets)
                : new EBookReaderTableOfContents(
                    EBookReaderTableOfContentsStatus.Available,
                    items);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error) when (
            error is EBookReaderException
                or InvalidDataException
                or IOException
                or XmlException
                or ArgumentException
                or FormatException
                or OverflowException)
        {
            return EBookReaderTableOfContents.Empty(
                EBookReaderTableOfContentsStatus.Invalid);
        }
    }

    private static void ReadNcxNavigationPoints(
        IEnumerable<XElement> navigationPoints,
        int depth,
        string navigationDirectory,
        string navigationPath,
        IReadOnlyDictionary<string, EBookReaderSpineItem> spineByPath,
        List<EBookReaderTocItem> items,
        ref int visitedEntries,
        CancellationToken cancellationToken)
    {
        if (depth > MaximumTocDepth)
            return;

        foreach (XElement navigationPoint in navigationPoints)
        {
            cancellationToken.ThrowIfCancellationRequested();
            visitedEntries += 1;
            if (visitedEntries > MaximumTocItems)
                throw InvalidContent();

            XElement[] contents = navigationPoint
                .Elements(NcxNamespace + "content")
                .ToArray();
            string? label = navigationPoint
                .Elements(NcxNamespace + "navLabel")
                .Select(navLabel => navLabel
                    .Elements(NcxNamespace + "text")
                    .ToArray())
                .Where(texts => texts.Length == 1)
                .Select(texts => NormalizeLabel(texts[0].Value))
                .FirstOrDefault(value => value is not null);
            string? href = contents.Length == 1
                ? (string?)contents[0].Attribute("src")
                : null;
            if (label is not null
                && TryResolveSpineTarget(
                    navigationDirectory,
                    navigationPath,
                    href,
                    spineByPath,
                    out EBookReaderSpineItem? spineItem,
                    out string? fragment))
            {
                if (items.Count >= MaximumTocItems)
                    throw InvalidContent();
                items.Add(new EBookReaderTocItem(
                    items.Count,
                    depth,
                    label,
                    spineItem.SpineIndex0,
                    spineItem.ArchivePath,
                    fragment));
            }

            XElement[] children = navigationPoint
                .Elements(NcxNamespace + "navPoint")
                .ToArray();
            if (children.Length > 0)
            {
                ReadNcxNavigationPoints(
                    children,
                    depth + 1,
                    navigationDirectory,
                    navigationPath,
                    spineByPath,
                    items,
                    ref visitedEntries,
                    cancellationToken);
            }
        }
    }

    private static void ReadNavigationList(
        XElement list,
        int depth,
        string navigationDirectory,
        string navigationPath,
        IReadOnlyDictionary<string, EBookReaderSpineItem> spineByPath,
        List<EBookReaderTocItem> items,
        ref int visitedEntries,
        CancellationToken cancellationToken)
    {
        if (depth > MaximumTocDepth)
            throw InvalidContent();

        foreach (XElement listItem in list
            .Elements(XhtmlNamespace + "li"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            visitedEntries += 1;
            if (visitedEntries > MaximumTocItems)
                throw InvalidContent();
            XElement? anchor = listItem.Elements()
                .Where(element =>
                    element.Name != XhtmlNamespace + "ol")
                .SelectMany(element =>
                    element.Name == XhtmlNamespace + "a"
                        ? [element]
                        : element.Descendants(
                            XhtmlNamespace + "a"))
                .FirstOrDefault();
            if (anchor is not null)
            {
                string? label = NormalizeLabel(anchor.Value);
                string? href = (string?)anchor.Attribute("href");
                if (label is not null
                    && TryResolveSpineTarget(
                        navigationDirectory,
                        navigationPath,
                        href,
                        spineByPath,
                        out EBookReaderSpineItem? spineItem,
                        out string? fragment))
                {
                    if (items.Count >= MaximumTocItems)
                        throw InvalidContent();
                    items.Add(new EBookReaderTocItem(
                        items.Count,
                        depth,
                        label,
                        spineItem.SpineIndex0,
                        spineItem.ArchivePath,
                        fragment));
                }
            }

            foreach (XElement nested in listItem
                .Elements(XhtmlNamespace + "ol"))
            {
                ReadNavigationList(
                    nested,
                    depth + 1,
                    navigationDirectory,
                    navigationPath,
                    spineByPath,
                    items,
                    ref visitedEntries,
                    cancellationToken);
            }
        }
    }

    private static bool TryResolveSpineTarget(
        string navigationDirectory,
        string navigationPath,
        string? href,
        IReadOnlyDictionary<string, EBookReaderSpineItem> spineByPath,
        [NotNullWhen(true)] out EBookReaderSpineItem? spineItem,
        out string? fragment)
    {
        spineItem = null;
        fragment = null;
        if (string.IsNullOrWhiteSpace(href)
            || href.Contains('?')
            || href.Contains('\\')
            || href.Contains(':'))
        {
            return false;
        }

        int hashIndex = href.IndexOf('#');
        string filePart = hashIndex < 0
            ? href
            : href[..hashIndex];
        string? fragmentPart = hashIndex < 0
            ? null
            : href[(hashIndex + 1)..];
        string decodedPath;
        try
        {
            decodedPath = Uri.UnescapeDataString(filePart);
            if (fragmentPart is { Length: > 0 })
            {
                fragment = Uri.UnescapeDataString(fragmentPart);
            }
        }
        catch (UriFormatException)
        {
            return false;
        }
        if (fragment is { Length: > MaximumTocFragmentLength }
            || fragment?.Any(char.IsControl) == true)
        {
            return false;
        }

        string targetPath;
        if (decodedPath.Length == 0)
        {
            targetPath = navigationPath;
        }
        else
        {
            string? resolved = ResolveRelativeArchivePath(
                navigationDirectory,
                decodedPath);
            if (resolved is null)
                return false;
            targetPath = resolved;
        }

        return spineByPath.TryGetValue(
            targetPath,
            out spineItem);
    }

    private static string? ResolveRelativeArchivePath(
        string baseDirectory,
        string path)
    {
        if (path.StartsWith('/')
            || path.Contains('\\')
            || path.Contains(':')
            || path.Contains('#')
            || path.Contains('?')
            || path.Contains('\0'))
        {
            return null;
        }

        var segments = new List<string>();
        if (baseDirectory.Length > 0)
            segments.AddRange(baseDirectory.Split('/'));
        foreach (string segment in path.Split('/'))
        {
            if (segment.Length == 0
                || segment.Any(char.IsControl))
            {
                return null;
            }
            if (segment == ".")
                continue;
            if (segment == "..")
            {
                if (segments.Count == 0)
                    return null;
                segments.RemoveAt(segments.Count - 1);
                continue;
            }
            segments.Add(segment);
        }
        return segments.Count == 0
            ? null
            : string.Join('/', segments);
    }

    private static Dictionary<string, EBookReaderSpineItem>
        BuildUnambiguousSpinePathMap(
            IReadOnlyList<EBookReaderSpineItem> spine)
    {
        var byPath = new Dictionary<
            string,
            List<EBookReaderSpineItem>>(StringComparer.Ordinal);
        foreach (EBookReaderSpineItem item in spine)
        {
            if (!byPath.TryGetValue(
                    item.ArchivePath,
                    out List<EBookReaderSpineItem>? items))
            {
                items = [];
                byPath.Add(item.ArchivePath, items);
            }
            items.Add(item);
        }

        return byPath
            .Where(pair => pair.Value.Count == 1)
            .ToDictionary(
                pair => pair.Key,
                pair => pair.Value[0],
                StringComparer.Ordinal);
    }

    private static bool IsTocNavigation(XElement navigation) =>
        HasProperty(
            (string?)navigation.Attribute(
                EpubNamespace + "type"),
            "toc");

    private static bool HasProperty(
        string? value,
        string expected) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Split(
                [' ', '\t', '\r', '\n'],
                StringSplitOptions.RemoveEmptyEntries)
            .Contains(expected, StringComparer.Ordinal);

    private static string? NormalizeLabel(string value)
    {
        string label = string.Join(
            ' ',
            value.Split(
                [' ', '\t', '\r', '\n'],
                StringSplitOptions.RemoveEmptyEntries));
        return label.Length is > 0 and <= MaximumTocLabelLength
            ? label
            : null;
    }

    private static bool HasCanonicalMimetype(byte[] content)
    {
        const int localHeaderSize = 30;
        const int minimalLength =
            localHeaderSize + MimetypeNameLength + MimetypeLength;
        if (content.Length < minimalLength
            || BinaryPrimitives.ReadUInt32LittleEndian(
                content.AsSpan(0, 4)) != 0x04034b50)
        {
            return false;
        }

        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(
            content.AsSpan(6, 2));
        ushort method = BinaryPrimitives.ReadUInt16LittleEndian(
            content.AsSpan(8, 2));
        uint compressed = BinaryPrimitives.ReadUInt32LittleEndian(
            content.AsSpan(18, 4));
        uint uncompressed = BinaryPrimitives.ReadUInt32LittleEndian(
            content.AsSpan(22, 4));
        ushort nameLength = BinaryPrimitives.ReadUInt16LittleEndian(
            content.AsSpan(26, 2));
        ushort extraLength = BinaryPrimitives.ReadUInt16LittleEndian(
            content.AsSpan(28, 2));
        if ((flags & 0x0008) != 0
            || method != 0
            || compressed != MimetypeLength
            || uncompressed != MimetypeLength
            || nameLength != MimetypeNameLength
            || extraLength != 0)
        {
            return false;
        }

        int nameOffset = localHeaderSize;
        int dataOffset = nameOffset + nameLength + extraLength;
        if (dataOffset + MimetypeLength > content.Length)
            return false;
        return content.AsSpan(nameOffset, MimetypeNameLength)
                .SequenceEqual(MimetypeName)
            && content.AsSpan(dataOffset, MimetypeLength)
                .SequenceEqual(Mimetype);
    }

    private static bool HasCanonicalMimetypeCentralDirectory(
        byte[] content)
    {
        const uint endOfCentralDirectorySignature = 0x06054b50;
        const uint centralDirectorySignature = 0x02014b50;
        const int endOfCentralDirectorySize = 22;
        const int centralHeaderSize = 46;
        const int maximumCommentLength = ushort.MaxValue;

        int endOffset = content.Length - endOfCentralDirectorySize;
        int minimumOffset = Math.Max(
            0,
            content.Length
                - endOfCentralDirectorySize
                - maximumCommentLength);
        while (endOffset >= minimumOffset
            && BinaryPrimitives.ReadUInt32LittleEndian(
                content.AsSpan(endOffset, 4))
                != endOfCentralDirectorySignature)
        {
            endOffset -= 1;
        }
        if (endOffset < minimumOffset
            || endOffset + endOfCentralDirectorySize
                + BinaryPrimitives.ReadUInt16LittleEndian(
                    content.AsSpan(endOffset + 20, 2)) != content.Length)
        {
            return false;
        }

        ushort diskNumber = BinaryPrimitives.ReadUInt16LittleEndian(
            content.AsSpan(endOffset + 4, 2));
        ushort centralDiskNumber = BinaryPrimitives.ReadUInt16LittleEndian(
            content.AsSpan(endOffset + 6, 2));
        ushort entriesOnDisk = BinaryPrimitives.ReadUInt16LittleEndian(
            content.AsSpan(endOffset + 8, 2));
        ushort totalEntries = BinaryPrimitives.ReadUInt16LittleEndian(
            content.AsSpan(endOffset + 10, 2));
        uint centralBytes = BinaryPrimitives.ReadUInt32LittleEndian(
            content.AsSpan(endOffset + 12, 4));
        uint centralOffset = BinaryPrimitives.ReadUInt32LittleEndian(
            content.AsSpan(endOffset + 16, 4));
        if (diskNumber != 0
            || centralDiskNumber != 0
            || entriesOnDisk != totalEntries
            || totalEntries is 0 or > MaximumEntries
            || centralBytes == uint.MaxValue
            || centralOffset == uint.MaxValue)
        {
            return false;
        }

        long centralEnd = (long)centralOffset + centralBytes;
        if (centralOffset + (long)centralBytes > endOffset)
            return false;

        int cursor = checked((int)centralOffset);
        int mimetypeRecords = 0;
        for (int index = 0; index < totalEntries; index += 1)
        {
            if (cursor < centralOffset
                || cursor > centralEnd - centralHeaderSize
                || BinaryPrimitives.ReadUInt32LittleEndian(
                    content.AsSpan(cursor, 4))
                    != centralDirectorySignature)
            {
                return false;
            }
            ushort method = BinaryPrimitives.ReadUInt16LittleEndian(
                content.AsSpan(cursor + 10, 2));
            uint compressed = BinaryPrimitives.ReadUInt32LittleEndian(
                content.AsSpan(cursor + 20, 4));
            uint uncompressed = BinaryPrimitives.ReadUInt32LittleEndian(
                content.AsSpan(cursor + 24, 4));
            ushort nameLength = BinaryPrimitives.ReadUInt16LittleEndian(
                content.AsSpan(cursor + 28, 2));
            ushort extraLength = BinaryPrimitives.ReadUInt16LittleEndian(
                content.AsSpan(cursor + 30, 2));
            ushort commentLength = BinaryPrimitives.ReadUInt16LittleEndian(
                content.AsSpan(cursor + 32, 2));
            uint localOffset = BinaryPrimitives.ReadUInt32LittleEndian(
                content.AsSpan(cursor + 42, 4));
            long next = (long)cursor + centralHeaderSize
                + nameLength + extraLength + commentLength;
            if (next > centralEnd || nameLength > content.Length - cursor)
                return false;
            if (content.AsSpan(
                    cursor + centralHeaderSize,
                    nameLength).SequenceEqual(MimetypeName))
            {
                mimetypeRecords += 1;
                if (mimetypeRecords != 1
                    || method != 0
                    || compressed != MimetypeLength
                    || uncompressed != MimetypeLength
                    || localOffset != 0)
                {
                    return false;
                }
            }
            cursor = checked((int)next);
        }
        return cursor == centralEnd && mimetypeRecords == 1;
    }

    private static ZipArchiveEntry RequireUnique(
        IReadOnlyDictionary<string, ZipArchiveEntry> entriesByName,
        string path)
    {
        return entriesByName.TryGetValue(path, out ZipArchiveEntry? entry)
            ? entry
            : throw InvalidContent();
    }

    private static XDocument ReadXml(
        ZipArchiveEntry entry,
        CancellationToken cancellationToken)
    {
        if (entry.Length <= 0
            || entry.Length > MaximumPackageXmlBytes)
        {
            throw InvalidContent();
        }

        using Stream stream = entry.Open();
        using var reader = XmlReader.Create(
            stream,
            new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaximumPackageXmlBytes,
                MaxCharactersFromEntities = 0
            });
        cancellationToken.ThrowIfCancellationRequested();
        XDocument document = XDocument.Load(reader);
        cancellationToken.ThrowIfCancellationRequested();
        return document;
    }

    private static XDocument ReadXmlAllowingDoctype(
        ZipArchiveEntry entry,
        CancellationToken cancellationToken)
    {
        if (entry.Length <= 0
            || entry.Length > MaximumPackageXmlBytes)
        {
            throw InvalidContent();
        }

        using Stream stream = entry.Open();
        using var reader = XmlReader.Create(
            stream,
            new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                MaxCharactersInDocument = MaximumPackageXmlBytes,
                MaxCharactersFromEntities = 0
            });
        cancellationToken.ThrowIfCancellationRequested();
        XDocument document = XDocument.Load(reader);
        cancellationToken.ThrowIfCancellationRequested();
        return document;
    }

    private static void EnsureEntryReadable(
        ZipArchiveEntry entry,
        CancellationToken cancellationToken)
    {
        using Stream stream = entry.Open();
        cancellationToken.ThrowIfCancellationRequested();
        Span<byte> first = stackalloc byte[1];
        if (stream.Read(first) != 1)
            throw InvalidContent();
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static byte[] ReadBoundedEntry(
        ZipArchiveEntry entry,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        if (entry.Length < 0 || entry.Length > maximumBytes)
            throw InvalidContent();
        var bytes = GC.AllocateUninitializedArray<byte>(
            checked((int)entry.Length));
        using Stream stream = entry.Open();
        int total = 0;
        while (total < bytes.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = stream.Read(bytes.AsSpan(total));
            if (read == 0)
                throw InvalidContent();
            total += read;
        }
        if (stream.ReadByte() >= 0)
            throw InvalidContent();
        return bytes;
    }

    private static string ResolveArchivePath(
        string? baseDirectory,
        string? href)
    {
        if (string.IsNullOrWhiteSpace(href)
            || href.StartsWith('/')
            || href.Contains('\\')
            || href.Contains(':')
            || href.Contains('#')
            || href.Contains('?'))
        {
            throw InvalidContent();
        }

        string decoded;
        try
        {
            decoded = Uri.UnescapeDataString(href);
        }
        catch (UriFormatException error)
        {
            throw InvalidContent(error);
        }
        if (decoded.Contains('\0')
            || decoded.Contains('\\')
            || decoded.Contains(':')
            || decoded.Contains('#')
            || decoded.Contains('?')
            || decoded.StartsWith('/'))
        {
            throw InvalidContent();
        }

        var segments = new List<string>();
        if (!string.IsNullOrEmpty(baseDirectory))
            segments.AddRange(baseDirectory.Split('/'));
        foreach (string segment in decoded.Split('/'))
        {
            if (segment is "" or "." or "..")
                throw InvalidContent();
            segments.Add(segment);
        }
        return string.Join('/', segments);
    }

    private static string ArchiveDirectory(string path)
    {
        int separator = path.LastIndexOf('/');
        return separator < 0 ? string.Empty : path[..separator];
    }

    private static bool IsSupportedContentDocument(string mediaType) =>
        StringComparer.OrdinalIgnoreCase.Equals(
            mediaType,
            "application/xhtml+xml")
        || StringComparer.OrdinalIgnoreCase.Equals(
            mediaType,
            "image/svg+xml");

    private static EBookReaderException InvalidContent(
        Exception? innerException = null) =>
        new("ebook.reader.invalid_content", innerException);

    private sealed record ManifestItem(
        string Id,
        string Path,
        string MediaType,
        string? Properties);
}

internal sealed record EpubPackageValidationResult(
    IReadOnlyList<EBookReaderSpineItem> SpineItems,
    EBookReaderTableOfContents TableOfContents);
