using System.Text.RegularExpressions;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Services;

public sealed class UiWriteCoverageTests
{
    private const string ProductRoot =
        "apps/media-desktop/src/TraceFold.Media.Desktop";

    [Fact]
    public void Desktop_direct_writes_use_the_shared_ui_gate()
    {
        var expectedCallSites = new Dictionary<string, int>(
            StringComparer.Ordinal)
        {
            ["Preferences/UiPreferencesViewModel.cs"] = 1,
            ["Pages/InboxViewModel.cs"] = 4,
            ["Pages/InboxViewModel.MissingRecord.cs"] = 1,
            ["Pages/SettingsViewModel.cs"] = 2,
            ["Pages/TaxonomyViewModel.cs"] = 4,
            ["Dialogs/LibraryBatchEditDialogViewModel.cs"] = 1,
            ["Dialogs/LibraryNamingDraftViewModel.cs"] = 2,
            ["Dialogs/TaxonomyMergeDialogViewModel.cs"] = 1
        };

        foreach ((string relativePath, int expected) in expectedCallSites)
        {
            string source = File.ReadAllText(
                FindFile(Path.Combine(ProductRoot, relativePath)));
            int actual = CountOccurrences(source, "_uiWrites?.Begin(");
            Assert.Equal(expected, actual);
        }

        string library = File.ReadAllText(
            FindFile(Path.Combine(ProductRoot, "Pages/LibraryViewModel.cs")));
        var expectedLibraryWrites = new Dictionary<
            string,
            (string Signature, string BackendCall)>(
            StringComparer.Ordinal)
        {
            ["ConfirmComicFolderImportAsync"] = (
                "private async Task ConfirmComicFolderImportAsync(",
                "_comicFolderImport.ImportPreviewAsync("),
            ["SetFavoriteAsync"] = (
                "private async Task SetFavoriteAsync(",
                "favoriteService.SetAsync("),
            ["ApplyFilterCoreAsync"] = (
                "private async Task ApplyFilterCoreAsync(",
                "CommitFilterCandidateCoreAsync("),
            ["TryApplyFilterCandidateAsync"] = (
                "public async Task<bool> TryApplyFilterCandidateAsync(",
                "CommitFilterCandidateCoreAsync("),
            ["ChangeSortAsync"] = (
                "public async Task ChangeSortAsync(",
                "_sortPreferences.SaveAsync("),
            ["RemoveMissingRecordAsync"] = (
                "private async Task RemoveMissingRecordAsync(",
                "_missingRecords.RemoveAsync("),
            ["ConfirmMissingRecordReassociationAsync"] = (
                "private async Task ConfirmMissingRecordReassociationAsync(",
                "ReassociateAsync("),
            ["UndoBatchAsync"] = (
                "private async Task UndoBatchAsync(",
                "_batchEditor.UndoLastAsync(")
        };

        Assert.Equal(
            expectedLibraryWrites.Keys.Order(StringComparer.Ordinal),
            EnclosingMethodNames(library, "_uiWrites?.Begin(")
                .Order(StringComparer.Ordinal));
        foreach ((
                     string method,
                     (string signature, string backendCall))
                 in expectedLibraryWrites)
        {
            string body = SliceMethod(library, signature);
            int gate = body.IndexOf(
                "_uiWrites?.Begin(",
                StringComparison.Ordinal);
            int write = body.IndexOf(
                backendCall,
                StringComparison.Ordinal);
            Assert.True(gate >= 0, method + " must acquire the shared UI gate.");
            Assert.True(
                write > gate,
                method + " must invoke its write only after acquiring the gate.");
            Assert.Equal(
                1,
                CountOccurrences(body, "_uiWrites?.Begin("));
        }
    }

    [Fact]
    public void Existing_backend_operations_are_not_wrapped_twice()
    {
        string source = File.ReadAllText(
            FindFile(Path.Combine(ProductRoot, "Pages", "InboxViewModel.cs")));

        Assert.Equal(
            0,
            CountOccurrences(
                SliceMethod(
                    source,
                    "private async Task IngestAsync(CancellationToken"),
                "_uiWrites?.Begin("));
        Assert.Equal(
            0,
            CountOccurrences(
                SliceMethod(
                    source,
                    "private async Task ShowConflictAsync("),
                "_uiWrites?.Begin("));
    }

    [Fact]
    public void Production_dialog_services_forward_the_same_ui_gate()
    {
        string batchService = File.ReadAllText(
            FindFile(Path.Combine(
                ProductRoot,
                "Dialogs",
                "WindowsLibraryBatchEditDialogService.cs")));
        Assert.Contains("IUiWriteGate uiWrites", batchService);
        Assert.Contains("uiWrites);", batchService);

        string taxonomyService = File.ReadAllText(
            FindFile(Path.Combine(
                ProductRoot,
                "Dialogs",
                "WindowsTaxonomyMaintenanceDialogService.cs")));
        Assert.Contains("IUiWriteGate uiWrites", taxonomyService);
        Assert.Contains("uiWrites);", taxonomyService);

        string batchViewModel = File.ReadAllText(
            FindFile(Path.Combine(
                ProductRoot,
                "Dialogs",
                "LibraryBatchEditDialogViewModel.cs")));
        Assert.Contains("uiWrites: uiWrites", batchViewModel);
    }

    private static int CountOccurrences(string source, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = source.IndexOf(
            value,
            index,
            StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    private static string SliceMethod(string source, string marker)
    {
        int start = source.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Missing method marker '{marker}'.");
        int open = source.IndexOf('{', start + marker.Length);
        Assert.True(open >= 0, $"Missing method body for '{marker}'.");
        int depth = 0;
        for (int index = open; index < source.Length; index++)
        {
            depth += source[index] switch
            {
                '{' => 1,
                '}' => -1,
                _ => 0
            };
            if (depth == 0)
            {
                return source[start..(index + 1)];
            }
        }

        throw new Xunit.Sdk.XunitException(
            $"Unterminated method body for '{marker}'.");
    }

    private static IEnumerable<string> EnclosingMethodNames(
        string source,
        string marker)
    {
        MatchCollection declarations = Regex.Matches(
            source,
            @"(?m)^    (?:public|private|internal|protected)\s+(?:async\s+)?[^\r\n=;]+\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\(");
        int index = 0;
        while ((index = source.IndexOf(
            marker,
            index,
            StringComparison.Ordinal)) >= 0)
        {
            Match? owner = declarations.Cast<Match>()
                .Where(match => match.Index < index)
                .LastOrDefault();
            Assert.NotNull(owner);
            yield return owner!.Groups["name"].Value;
            index += marker.Length;
        }
    }

    private static string FindFile(string relativePath)
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            string path = Path.Combine(
                current.FullName,
                relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(path))
            {
                return path;
            }

            current = current.Parent;
        }

        throw new FileNotFoundException(
            "Repository file is missing: " + relativePath);
    }
}
