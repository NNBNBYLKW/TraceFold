using System.Globalization;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Desktop.Localization;

namespace TraceFold.Media.Desktop.Pages;

public sealed class LibraryMissingRecordViewModel(
    LibraryMissingRecordDto record,
    IUiStringProvider strings)
{
    public LibraryMissingRecordDto Record { get; } = record;

    public Guid AssetId => Record.AssetId;

    public string DisplayName => Record.DisplayName;

    public string ActualFilename => Record.ActualFilename;

    public string RelativePath => Record.RelativePath;

    public long ExpectedMetadataVersion => Record.ExpectedMetadataVersion;

    public long? ExpectedLifecycleVersion =>
        Record.ExpectedLifecycleVersion;

    public LibraryAssetEntryKind EntryKind => Record.EntryKind;

    public string AccessibleName { get; } = string.Format(
        CultureInfo.CurrentCulture,
        strings.Get(UiTextKey.LibraryMissingRecordAccessibleName),
        record.DisplayName,
        record.ActualFilename);

    public bool ContentsEqual(LibraryMissingRecordDto candidate) =>
        Record.AssetId == candidate.AssetId
        && StringComparer.Ordinal.Equals(Record.ActualFilename, candidate.ActualFilename)
        && StringComparer.Ordinal.Equals(Record.DisplayName, candidate.DisplayName)
        && StringComparer.Ordinal.Equals(Record.RelativePath, candidate.RelativePath)
        && Record.ExpectedMetadataVersion == candidate.ExpectedMetadataVersion
        && Record.ExpectedLifecycleVersion == candidate.ExpectedLifecycleVersion
        && Record.EntryKind == candidate.EntryKind
        && Record.CreatedAtUtc == candidate.CreatedAtUtc;
}
