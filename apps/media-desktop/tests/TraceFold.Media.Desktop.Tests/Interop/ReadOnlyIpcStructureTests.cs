using Xunit;
using System.Reflection;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Tests.Support;

namespace TraceFold.Media.Desktop.Tests.Interop;

public sealed class ReadOnlyIpcStructureTests
{
    [Fact]
    public async Task Settings_expose_explicit_enable_revoke_and_copy_actions()
    {
        string xaml = await File.ReadAllTextAsync(
            DesktopSource("Pages/SettingsPage.xaml"),
            TestContext.Current.CancellationToken);

        Assert.Contains(
            "x:Name=\"ReadOnlyIpcTab\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind ReadOnlyIpc.EnableCommand}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind ReadOnlyIpc.RevokeCommand}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind ReadOnlyIpc.CopyConnectionInfoCommand}\"",
            xaml,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "{x:Bind ReadOnlyIpc.Token",
            xaml,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Settings_disclose_exact_job_lookup_before_enable_in_both_languages()
    {
        string english = await File.ReadAllTextAsync(
            DesktopSource("Strings/en-US/Resources.resw"),
            TestContext.Current.CancellationToken);
        string chinese = await File.ReadAllTextAsync(
            DesktopSource("Strings/zh-Hans/Resources.resw"),
            TestContext.Current.CancellationToken);

        Assert.Contains(
            "processing-result lookup for one explicitly supplied job ID",
            english,
            StringComparison.Ordinal);
        Assert.Contains(
            "Job lookup cannot enumerate tasks",
            english,
            StringComparison.Ordinal);
        Assert.Contains(
            "单个作业 ID 查询处理结果",
            chinese,
            StringComparison.Ordinal);
        Assert.Contains(
            "作业查询不能枚举任务",
            chinese,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Transport_is_current_user_only_and_serial()
    {
        string source = await File.ReadAllTextAsync(
            DesktopSource("Interop/ReadOnlyIpcListener.cs"),
            TestContext.Current.CancellationToken);

        Assert.Contains(
            "PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "InteropProtocol.MaximumConcurrentRequests",
            source,
            StringComparison.Ordinal);
        Assert.DoesNotContain("FileStream", source, StringComparison.Ordinal);
        Assert.DoesNotContain("DbContext", source, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Composition_registers_one_provider_and_shutdown_owner()
    {
        string source = await File.ReadAllTextAsync(
            DesktopSource("Composition/DesktopCompositionRoot.cs"),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            1,
            source.Split(
                "AddSingleton<IInteropReadSessionProvider>",
                StringSplitOptions.None).Length - 1);
        Assert.Equal(
            1,
            source.Split(
                "AddSingleton<IReadOnlyIpcShutdown>",
                StringSplitOptions.None).Length - 1);
        Assert.Contains(
            "GetRequiredService<ReadOnlyIpcAccessService>()",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "new CurrentHostInteropReadUseFactory",
            source,
            StringComparison.Ordinal);
        Assert.Contains("managedLease", source, StringComparison.Ordinal);
        Assert.Contains("paths", source, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "IDbContextFactory",
            source,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "CreateDbContextAsync",
            source,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Initial_host_marks_ready_after_start_and_before_window()
    {
        string source = await File.ReadAllTextAsync(
            DesktopSource("App.xaml.cs"),
            TestContext.Current.CancellationToken);
        int start = source.IndexOf(
            "await _host.StartAsync();",
            StringComparison.Ordinal);
        Assert.True(start >= 0);
        int ready = source.IndexOf(
            ".MarkHostReady();",
            start,
            StringComparison.Ordinal);
        int window = source.IndexOf(
            "MainWindow window = _host.Services.GetRequiredService<MainWindow>();",
            start,
            StringComparison.Ordinal);

        Assert.True(ready > start);
        Assert.True(window > ready);
    }

    [Fact]
    public async Task Pending_target_is_ready_only_after_adopt_and_main_commit()
    {
        string source = await File.ReadAllTextAsync(
            DesktopSource("App.xaml.cs"),
            TestContext.Current.CancellationToken);
        int start = source.IndexOf(
            "await targetHost.StartAsync(cancellationToken);",
            StringComparison.Ordinal);
        Assert.True(start >= 0);
        int adopt = source.IndexOf(
            "ManagedSpaceLaunchSession.AdoptAcquiredLease(",
            start,
            StringComparison.Ordinal);
        Assert.True(adopt > start);
        int commit = source.IndexOf(
            "_host = targetHost;",
            adopt,
            StringComparison.Ordinal);
        Assert.True(commit > adopt);
        int ready = source.IndexOf(
            "targetReadOnlyIpc.MarkHostReady();",
            start,
            StringComparison.Ordinal);

        Assert.True(ready > commit);
    }

    [Fact]
    public async Task Interop_sources_do_not_acquire_forbidden_capabilities()
    {
        string folder = Path.GetDirectoryName(
            DesktopSource("Interop/ReadOnlyIpcListener.cs"))!;
        string[] sources = await Task.WhenAll(
            Directory.GetFiles(folder, "*.cs")
                .Select(path => File.ReadAllTextAsync(
                    path,
                    TestContext.Current.CancellationToken)));
        string combined = string.Join('\n', sources);

        foreach (string forbidden in new[]
        {
            "DbContext",
            "SqliteConnection",
            "Process.Start",
            "ProcessStartInfo",
            "File.Open",
            "FileStream",
            "ShellExecute"
        })
        {
            Assert.DoesNotContain(
                forbidden,
                combined,
                StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Every_read_only_ipc_key_is_bilingual_with_matching_placeholders()
    {
        string[] keys =
        [
            .. typeof(UiTextKey)
                .GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(field => field.IsLiteral
                    && field.FieldType == typeof(string))
                .Select(field =>
                    (string)field.GetRawConstantValue()!)
                .Where(value => value.StartsWith(
                    "ReadOnlyIpc",
                    StringComparison.Ordinal))
        ];
        IUiStringProvider english =
            UiStringTestData.FromResources("en-US", keys);
        IUiStringProvider chinese =
            UiStringTestData.FromResources("zh-Hans", keys);

        Assert.NotEmpty(keys);
        foreach (string key in keys)
        {
            string en = english.Get(key);
            string zh = chinese.Get(key);
            Assert.False(string.IsNullOrWhiteSpace(en), key);
            Assert.False(string.IsNullOrWhiteSpace(zh), key);
            Assert.Equal(Placeholders(en), Placeholders(zh));
        }
    }

    private static string[] Placeholders(string value) =>
        value.Split('{', '}')
            .Where((_, index) => index % 2 == 1)
            .OrderBy(item => item, StringComparer.Ordinal)
            .ToArray();

    private static string DesktopSource(string relativePath)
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
                relativePath);
            if (File.Exists(candidate)) return candidate;
            current = current.Parent;
        }

        throw new FileNotFoundException(
            $"Desktop source is missing: {relativePath}");
    }
}
