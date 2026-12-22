using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class MigrationPreviewStructureTests
{
    [Fact]
    public async Task Card_thumbnails_use_the_tracked_operation_loader()
    {
        string inboxCard = await File.ReadAllTextAsync(
            DesktopSource("Pages", "InboxCardViewModel.cs"),
            TestContext.Current.CancellationToken);
        string libraryCard = await File.ReadAllTextAsync(
            DesktopSource("Pages", "LibraryCardViewModel.cs"),
            TestContext.Current.CancellationToken);
        string inbox = await File.ReadAllTextAsync(
            DesktopSource("Pages", "InboxViewModel.cs"),
            TestContext.Current.CancellationToken);
        string library = await File.ReadAllTextAsync(
            DesktopSource("Pages", "LibraryViewModel.cs"),
            TestContext.Current.CancellationToken);

        Assert.DoesNotContain(
            "new BitmapImage",
            inboxCard,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "new BitmapImage",
            libraryCard,
            StringComparison.Ordinal);
        Assert.Contains(
            "_thumbnailLoader.LoadAsync",
            inbox,
            StringComparison.Ordinal);
        Assert.Contains(
            "_thumbnailLoader.LoadAsync",
            library,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_preview_consumer_binds_the_operation_coordinator()
    {
        string inbox = await File.ReadAllTextAsync(
            DesktopSource("Pages", "InboxPage.xaml"),
            TestContext.Current.CancellationToken);
        string library = await File.ReadAllTextAsync(
            DesktopSource("Pages", "LibraryPage.xaml"),
            TestContext.Current.CancellationToken);
        string conflict = await File.ReadAllTextAsync(
            DesktopSource("Dialogs", "ConflictComparisonDialog.xaml.cs"),
            TestContext.Current.CancellationToken);
        string previewControl = await File.ReadAllTextAsync(
            DesktopSource("Controls", "MediaPreviewControl.xaml.cs"),
            TestContext.Current.CancellationToken);

        Assert.Contains(
            "ViewModel.PreviewOperationCoordinator",
            inbox,
            StringComparison.Ordinal);
        Assert.Contains(
            "ViewModel.PreviewOperationCoordinator",
            library,
            StringComparison.Ordinal);
        Assert.Contains(
            "IncomingPreviewControl.OperationCoordinator = operations;",
            conflict,
            StringComparison.Ordinal);
        Assert.Contains(
            "SelectedPreviewControl.OperationCoordinator = operations;",
            conflict,
            StringComparison.Ordinal);
        Assert.Contains(
            "if (coordinator is null)",
            previewControl,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Preview_lease_binding_never_disposes_an_applied_owner_directly()
    {
        string previewControl = await File.ReadAllTextAsync(
            DesktopSource("Controls", "MediaPreviewControl.xaml.cs"),
            TestContext.Current.CancellationToken);
        int changeStart = previewControl.IndexOf(
            "private static void OnReadLeaseChanged",
            StringComparison.Ordinal);
        int stopStart = previewControl.IndexOf(
            "public async Task StopAsync",
            StringComparison.Ordinal);
        Assert.True(
            changeStart >= 0 && stopStart > changeStart);
        string transition = previewControl[changeStart..stopStart];
        Assert.Contains(
            "!ReferenceEquals(control._readLease, previousLease)",
            transition,
            StringComparison.Ordinal);
        Assert.Contains(
            "await _changeGate.WaitAsync();",
            transition,
            StringComparison.Ordinal);
        Assert.Contains(
            "_readLeaseOwner.RetireUnappliedAsync(lease)",
            transition,
            StringComparison.Ordinal);

        int releasePresentation = previewControl.IndexOf(
            "await ReleasePresentationAsync(readLease);",
            StringComparison.Ordinal);
        int retainAppliedLease = previewControl.IndexOf(
            "_readLeaseOwner.SetApplied(readLease);",
            releasePresentation,
            StringComparison.Ordinal);
        Assert.True(
            releasePresentation >= 0
            && retainAppliedLease > releasePresentation);
        Assert.Contains(
            "await _readLeaseOwner.ReleaseAppliedAsync(",
            previewControl,
            StringComparison.Ordinal);

        Assert.True(
            HasSharedPreviewCancellationBinding(previewControl));

        const string bindCall = "_leaseCancellation.Bind(";
        int bindStart = previewControl.IndexOf(
            "            " + bindCall,
            StringComparison.Ordinal);
        int bindEnd = previewControl.IndexOf(
            ");",
            bindStart,
            StringComparison.Ordinal) + 2;
        Assert.True(bindStart > retainAppliedLease && bindEnd > bindStart);
        string bindStatement = previewControl[bindStart..bindEnd];
        string legacyShape = previewControl.Remove(
            bindStart,
            bindEnd - bindStart);
        int elseLease = legacyShape.IndexOf(
            "token = _operationLease.CancellationToken;",
            StringComparison.Ordinal);
        Assert.True(elseLease >= 0);
        legacyShape = legacyShape.Insert(
            elseLease + "token = _operationLease.CancellationToken;".Length,
            Environment.NewLine + bindStatement);
        Assert.False(HasSharedPreviewCancellationBinding(legacyShape));
    }

    [Fact]
    public async Task Managed_migration_button_uses_only_the_command_gate()
    {
        string settings = await File.ReadAllTextAsync(
            DesktopSource("Pages", "SettingsPage.xaml"),
            TestContext.Current.CancellationToken);
        int start = settings.IndexOf(
            "AutomationProperties.AutomationId=\"StartManagedSpaceMigration\"",
            StringComparison.Ordinal);
        int end = settings.IndexOf("/>", start, StringComparison.Ordinal);

        Assert.True(start >= 0);
        Assert.True(end > start);
        string button = settings[start..end];
        Assert.Contains(
            "Command=\"{x:Bind Migration.RelocateCommand}\"",
            button,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "IsEnabled=",
            button,
            StringComparison.Ordinal);
        Assert.Contains(
            "Text=\"{x:Bind Migration.DestinationParentDirectory, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}\"",
            settings,
            StringComparison.Ordinal);
        Assert.Contains(
            "Text=\"{x:Bind Migration.DirectoryName, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}\"",
            settings,
            StringComparison.Ordinal);
    }

    private static string DesktopSource(
        string directory,
        string fileName)
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            string candidate = Path.Combine(
                current.FullName,
                "apps",
                "media-desktop",
                "src",
                "TraceFold.Media.Desktop",
                directory,
                fileName);
            if (File.Exists(candidate))
                return candidate;
            current = current.Parent;
        }

        throw new FileNotFoundException(
            $"Desktop source is missing: {directory}/{fileName}");
    }

    private static bool HasSharedPreviewCancellationBinding(
        string source)
    {
        const string bindCall = "_leaseCancellation.Bind(";
        int tokenStart = source.IndexOf(
            "CancellationToken token;",
            StringComparison.Ordinal);
        int mediaKind = source.IndexOf(
            "if (descriptor.MediaKind == MediaKind.Image)",
            tokenStart,
            StringComparison.Ordinal);
        int trackedBranch = source.IndexOf(
            "if (readLease is not null)",
            tokenStart,
            StringComparison.Ordinal);
        int operationBranch = source.IndexOf(
            "else",
            trackedBranch,
            StringComparison.Ordinal);
        if (tokenStart < 0
            || mediaKind <= tokenStart
            || trackedBranch <= tokenStart
            || operationBranch <= trackedBranch)
        {
            return false;
        }

        int operationOpen = source.IndexOf(
            '{',
            operationBranch);
        int operationClose = MatchingBrace(source, operationOpen);
        if (operationOpen < 0 || operationClose < operationOpen)
            return false;

        string trackedText = source[trackedBranch..operationBranch];
        string operationText = source[operationOpen..(operationClose + 1)];
        string sharedText = source[(operationClose + 1)..mediaKind];
        int bindCount = source.Split(
            bindCall,
            StringSplitOptions.None).Length - 1;
        return bindCount == 1
            && !trackedText.Contains(bindCall, StringComparison.Ordinal)
            && !operationText.Contains(bindCall, StringComparison.Ordinal)
            && sharedText.Contains(bindCall, StringComparison.Ordinal);
    }

    private static int MatchingBrace(string source, int open)
    {
        if (open < 0)
            return -1;

        int depth = 0;
        for (int index = open; index < source.Length; index++)
        {
            if (source[index] == '{')
                depth++;
            else if (source[index] == '}'
                && --depth == 0)
            {
                return index;
            }
        }

        return -1;
    }
}
