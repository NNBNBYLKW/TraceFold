using System.Reflection;
using TraceFold.Media.ReaderProbe;
using Xunit;

namespace TraceFold.Media.ReaderProbe.Tests;

public sealed class WindowInitializationLifetimeTests
{
    [Fact]
    public void Open_window_allows_one_initialization_publication()
    {
        var lifetime = new WindowInitializationLifetime();
        int publications = 0;

        bool published = lifetime.TryPublish(() => publications++);

        Assert.True(published);
        Assert.Equal(1, publications);
    }

    [Fact]
    public async Task Close_before_late_initialization_continuation_prevents_publication()
    {
        var lifetime = new WindowInitializationLifetime();
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> continuation = ResumeAfterReleaseAsync(
            release.Task,
            lifetime,
            TestContext.Current.CancellationToken);

        Assert.True(lifetime.Close());
        release.SetResult();
        bool published = await continuation.WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.False(lifetime.IsOpen);
        Assert.False(published);
    }

    private static async Task<bool> ResumeAfterReleaseAsync(
        Task release,
        WindowInitializationLifetime lifetime,
        CancellationToken cancellationToken)
    {
        await release.WaitAsync(cancellationToken);
        return lifetime.TryPublish(() => { });
    }

    [Fact]
    public void Repeated_close_is_idempotent()
    {
        var lifetime = new WindowInitializationLifetime();

        Assert.True(lifetime.Close());
        Assert.False(lifetime.Close());
    }

    [Fact]
    public void Main_window_checks_both_initialization_awaits_before_ui_publication()
    {
        string source = ReadMainWindowSource();

        Assert.True(HasLifecycleGuards(source));
        Assert.Contains(
            "windowLifetime.Close();",
            source,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Pre_guard_initialization_shape_is_rejected()
    {
        const string oldShape = """
            environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, profile, options);
            await Reader.EnsureCoreWebView2Async(environment);
            var core = Reader.CoreWebView2;
            core.Navigate(ShellUri);
            """;

        Assert.False(HasLifecycleGuards(oldShape));
    }

    private static bool HasLifecycleGuards(string source)
    {
        int environmentAwait = source.IndexOf(
            "await CoreWebView2Environment.CreateWithOptionsAsync",
            StringComparison.Ordinal);
        if (environmentAwait < 0)
        {
            return false;
        }

        int environmentGuard = source.IndexOf(
            "if (!windowLifetime.IsOpen) return;",
            environmentAwait,
            StringComparison.Ordinal);
        if (environmentGuard <= environmentAwait)
        {
            return false;
        }

        int webViewAwait = source.IndexOf(
            "await Reader.EnsureCoreWebView2Async(createdEnvironment);",
            environmentGuard,
            StringComparison.Ordinal);
        if (webViewAwait <= environmentGuard)
        {
            return false;
        }

        int publicationGuard = source.IndexOf(
            "windowLifetime.TryPublish(",
            webViewAwait,
            StringComparison.Ordinal);
        return publicationGuard > webViewAwait;
    }

    private static string ReadMainWindowSource()
    {
        Assembly assembly = typeof(WindowInitializationLifetimeTests).Assembly;
        using Stream stream = assembly.GetManifestResourceStream(
            "MainWindow.xaml.cs") ?? throw new InvalidOperationException(
                "Embedded MainWindow source is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
