using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Comics;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Comics;

/// <summary>Memory streams and supplied use/session substitutes only; no actual Root/DB permission or reader IO.</summary>
public sealed class ComicLifecycleReadUseTests
{
    [Fact]
    public async Task Closing_session_joins_every_returned_page_before_source_and_use_close()
    {
        var fixture = new Fixture();
        ComicPageContent first = await fixture.Session.OpenPageAsync(fixture.PageId, TestContext.Current.CancellationToken);
        ComicPageContent second = await fixture.Session.OpenPageAsync(fixture.PageId, TestContext.Current.CancellationToken);
        Task closing = fixture.Session.DisposeAsync().AsTask();
        Assert.False(closing.IsCompleted);
        Assert.False(fixture.Use.Closed);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => fixture.Session.OpenPageAsync(fixture.PageId, TestContext.Current.CancellationToken));
        await first.DisposeAsync();
        Assert.False(closing.IsCompleted);
        Assert.False(fixture.Pages.Closed);
        await second.DisposeAsync();
        await closing.WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "page-close", "page-close", "source-close", "use-close" }, fixture.Events);
    }

    [Fact]
    public async Task Session_cancellation_joins_a_pending_open_before_releasing_the_use()
    {
        var fixture = new Fixture();
        fixture.Pages.WaitForCancellation = true;
        Task<ComicPageContent> opening = fixture.Session.OpenPageAsync(fixture.PageId, TestContext.Current.CancellationToken);
        await fixture.Pages.Opened.Task.WaitAsync(TestContext.Current.CancellationToken);
        Task closing = fixture.Session.DisposeAsync().AsTask();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => opening);
        await closing.WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "source-close", "use-close" }, fixture.Events);
    }

    [Fact]
    public async Task Cancellation_callback_error_does_not_abandon_pending_open_or_close_order()
    {
        var fixture = new Fixture();
        var callback = new IOException("supplied cancellation callback");
        fixture.Pages.WaitForCancellation = true;
        fixture.Pages.CallbackFailure = callback;
        Task<ComicPageContent> opening = fixture.Session.OpenPageAsync(fixture.PageId, TestContext.Current.CancellationToken);
        await fixture.Pages.Opened.Task.WaitAsync(TestContext.Current.CancellationToken);
        Task closing = fixture.Session.DisposeAsync().AsTask();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => opening);
        AggregateException failure = await Assert.ThrowsAnyAsync<AggregateException>(() => closing);
        Assert.Contains(callback, failure.Flatten().InnerExceptions);
        Assert.True(fixture.Pages.Closed);
        Assert.True(fixture.Use.Closed);
        Assert.Equal(new[] { "source-close", "use-close" }, fixture.Events);
    }

    [Fact]
    public async Task Source_close_failure_retains_use_and_exact_session_for_a_later_owned_retry()
    {
        var fixture = new Fixture();
        var primary = new IOException("supplied source close unknown");
        fixture.Pages.CloseFailure = primary;
        Assert.Same(primary, await Assert.ThrowsAsync<IOException>(() => fixture.Session.DisposeAsync().AsTask()));
        Assert.False(fixture.Use.Closed);
        Assert.Contains(fixture.Session, fixture.Retained);
        fixture.Pages.CloseFailure = null;
        await fixture.Session.DisposeAsync();
        Assert.True(fixture.Use.Closed);
        Assert.Empty(fixture.Retained);
    }

    [Fact]
    public async Task Use_close_failure_keeps_the_blocker_and_does_not_reclose_a_confirmed_source()
    {
        var fixture = new Fixture();
        var primary = new IOException("supplied use close unknown");
        fixture.Use.CloseFailure = primary;
        Assert.Same(primary, await Assert.ThrowsAsync<IOException>(() => fixture.Session.DisposeAsync().AsTask()));
        Assert.True(fixture.Pages.Closed);
        Assert.False(fixture.Use.Closed);
        Assert.Contains(fixture.Session, fixture.Retained);
        fixture.Use.CloseFailure = null;
        await fixture.Session.DisposeAsync();
        Assert.Equal(1, fixture.Pages.CloseCalls);
        Assert.True(fixture.Use.Closed);
        Assert.Empty(fixture.Retained);
    }

    [Fact]
    public async Task Failed_page_close_cannot_release_the_session_use_or_lose_the_page_resource()
    {
        var fixture = new Fixture();
        ComicPageContent page = await fixture.Session.OpenPageAsync(fixture.PageId, TestContext.Current.CancellationToken);
        var primary = new IOException("supplied page close unknown");
        fixture.Pages.Streams[0].CloseFailure = primary;
        Assert.Same(primary, await Assert.ThrowsAsync<IOException>(() => page.DisposeAsync().AsTask()));
        await Assert.ThrowsAsync<IOException>(() => fixture.Session.DisposeAsync().AsTask());
        Assert.False(fixture.Pages.Closed);
        Assert.False(fixture.Use.Closed);
        Assert.Contains(fixture.Session, fixture.Retained);
        fixture.Pages.Streams[0].CloseFailure = null;
        await fixture.Session.DisposeAsync();
        Assert.True(fixture.Pages.Streams[0].Closed);
        Assert.True(fixture.Pages.Closed);
        Assert.True(fixture.Use.Closed);
        Assert.Empty(fixture.Retained);
    }

    [Fact]
    public async Task Unknown_parent_use_does_not_begin_a_page_open()
    {
        var fixture = new Fixture();
        var primary = new IOException("supplied inactive parent");
        fixture.Use.EnsureFailure = primary;
        Assert.Same(primary, await Assert.ThrowsAsync<IOException>(() =>
            fixture.Session.OpenPageAsync(fixture.PageId, TestContext.Current.CancellationToken)));
        Assert.Empty(fixture.Pages.Streams);
        fixture.Use.EnsureFailure = null;
        await fixture.Session.DisposeAsync();
        Assert.True(fixture.Use.Closed);
    }

    private sealed class Fixture
    {
        public readonly List<string> Events = [];
        public readonly HashSet<IAsyncDisposable> Retained = new(ReferenceEqualityComparer.Instance);
        public readonly FakePages Pages;
        public readonly FakeUse Use;
        public readonly IComicSourceSession Session;
        public Guid PageId => Pages.Manifest.Pages[0].PageId;
        public Fixture()
        {
            Pages = new(Events); Use = new(Events);
            Session = LibraryComicContentSource.HoldSession(Pages, Use, value => Retained.Add(value), value => Retained.Remove(value));
        }
    }
    private sealed class FakePages : IComicSourceSession
    {
        private readonly List<string> _events;
        private readonly TaskCompletionSource _never = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly List<PageStream> Streams = [];
        public ComicSourceManifest Manifest { get; }
        public bool Closed, WaitForCancellation;
        public int CloseCalls;
        public Exception? CloseFailure, CallbackFailure;
        public FakePages(List<string> events)
        {
            _events = events;
            string hash = new('A', 64);
            Guid page = ComicPageIdentity.Create(hash, 0, "1.png");
            Manifest = ComicSourceManifest.FromArchive(new(hash, 10,
                [new(page, 0, 0, "1.png", ComicImageFormat.Png, 3, 3, 0, 1, 1)]));
        }
        public async Task<ComicPageContent> OpenPageAsync(Guid pageId, CancellationToken token)
        {
            Opened.TrySetResult();
            if (WaitForCancellation)
            {
                using CancellationTokenRegistration registration = token.Register(() =>
                { if (CallbackFailure is not null) throw CallbackFailure; });
                await _never.Task.WaitAsync(token);
            }
            token.ThrowIfCancellationRequested();
            var stream = new PageStream(_events); Streams.Add(stream);
            return new(pageId, ComicImageFormat.Png, 1, 1, stream);
        }
        public ValueTask DisposeAsync()
        {
            CloseCalls++;
            if (CloseFailure is not null) return ValueTask.FromException(CloseFailure);
            Closed = true; _events.Add("source-close"); return ValueTask.CompletedTask;
        }
    }
    private sealed class PageStream(List<string> events) : MemoryStream(new byte[] { 1, 2, 3 }, false)
    {
        public bool Closed;
        public Exception? CloseFailure;
        protected override void Dispose(bool disposing)
        {
            if (disposing && !Closed) { Closed = true; events.Add("page-close"); }
            base.Dispose(disposing);
        }
        public override ValueTask DisposeAsync()
        {
            if (CloseFailure is not null) return ValueTask.FromException(CloseFailure);
            Dispose(); return ValueTask.CompletedTask;
        }
    }
    private sealed class FakeUse(List<string> events) : ILibraryLifecycleReadUse
    {
        public LibraryLifecycleHostScope Scope { get; } = new(SpaceIdentityState.Assigned, new(Guid.NewGuid()), Guid.NewGuid());
        public Guid? AssetId { get; } = Guid.NewGuid(); // Fixture metadata, never production admission proof.
        public string? NormalizedRelativePath => "1.PNG";
        public RootIdentitySnapshot DataRoot => throw new NotSupportedException("No root is probed by this memory fixture.");
        public RootIdentitySnapshot? LibraryRoot => null;
        public string DatabasePath => "not-opened";
        public bool Closed;
        public Exception? CloseFailure, EnsureFailure;
        public void EnsureActive()
        {
            if (EnsureFailure is not null) throw EnsureFailure;
            ObjectDisposedException.ThrowIf(Closed, this);
        }
        public ValueTask DisposeAsync()
        {
            if (CloseFailure is not null) return ValueTask.FromException(CloseFailure);
            Closed = true; events.Add("use-close"); return ValueTask.CompletedTask;
        }
    }
}
