using TraceFold.Media.Application.Comics;
using TraceFold.Media.Infrastructure.Comics;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Comics;

/// <summary>Only supplied IAsyncDisposable/Task resources. No EF, SQLite, file, Root, Host or native execution.</summary>
public sealed class ComicReconciliationResourceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Creation_hands_the_exact_context_to_the_owner_before_validation_and_double_failure(
        bool validationContext)
    {
        var fixture = new Fixture();
        fixture.Resources.Transaction = null;
        fixture.Resources.Context = null;
        if (validationContext)
        {
            fixture.Resources.ValidationContext = null;
            fixture.Resources.Physical = null; // Initial validation precedes physical acquisition.
        }
        Resource actual = validationContext ? fixture.Validation : fixture.Context;
        var primary = new IOException("supplied validation failure after context creation");
        var cleanup = new IOException("supplied same actual context close failure");
        actual.Failure = cleanup;
        int creations = 0, validations = 0;
        Exception? body = null;
        Exception? observed = await Record.ExceptionAsync(async () =>
        {
            try
            {
                await fixture.Resources.CreateContextBeforeValidationAsync(
                    token =>
                    {
                        token.ThrowIfCancellationRequested(); creations++;
                        return Task.FromResult<IAsyncDisposable>(actual);
                    },
                    (owned, token) =>
                    {
                        token.ThrowIfCancellationRequested(); validations++;
                        Assert.Same(actual, owned);
                        Assert.Same(actual, validationContext ? fixture.Resources.ValidationContext : fixture.Resources.Context);
                        Assert.Equal(0, actual.Calls);
                        throw primary;
                    }, validationContext, TestContext.Current.CancellationToken);
            }
            catch (Exception error) { body = error; throw; }
            finally { await fixture.Resources.ClosePreservingFailureAsync(body); }
        });
        Assert.Equal(1, creations);
        Assert.Equal(1, validations);
        Assert.Same(primary, observed);
        Assert.Same(actual, validationContext ? fixture.Resources.ValidationContext : fixture.Resources.Context);
        Assert.Same(cleanup, Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<Exception>>(
            primary.Data[EfComicReadingStore.ReconciliationResources.CleanupFailuresKey])));
        Assert.Contains(fixture.Resources, fixture.Retained);
        Assert.Equal(0, fixture.Physical.Calls);
        if (!validationContext)
        {
            Assert.Same(fixture.Physical, fixture.Resources.Physical);
            Assert.Equal(0, fixture.Validation.Calls);
        }
        actual.Failure = null;
        await fixture.Resources.DisposeAsync();
        Assert.Empty(fixture.Retained);
        Assert.Equal(!validationContext, fixture.Physical.Closed);
    }

    [Theory]
    [InlineData("transaction")]
    [InlineData("context")]
    [InlineData("validation-context")]
    public async Task Unknown_database_close_retains_the_remaining_chain_and_never_closes_physical(string failedStage)
    {
        var fixture = new Fixture();
        var close = new IOException("supplied " + failedStage + " close unknown");
        fixture.ByName(failedStage).Failure = close;
        ComicException failure = await Assert.ThrowsAsync<ComicException>(() => fixture.Resources.ClosePreservingFailureAsync(null).AsTask());
        Assert.Same(close, failure.InnerException);
        Assert.Equal("NotAttempted", failure.Data[EfComicReadingStore.ReconciliationResources.CommitKnowledgeKey]);
        Assert.Equal(failedStage, failure.Data[EfComicReadingStore.ReconciliationResources.CloseStageKey]);
        Assert.False(fixture.Physical.Closed);
        Assert.Equal(0, fixture.Physical.Calls);
        Assert.Contains(fixture.Resources, fixture.Retained);
        IReadOnlyList<string> pending = Assert.IsAssignableFrom<IReadOnlyList<string>>(
            failure.Data[EfComicReadingStore.ReconciliationResources.PendingResourcesKey]);
        Assert.Contains(failedStage, pending);
        Assert.Contains("physical/read-use", pending);
        fixture.ByName(failedStage).Failure = null;
        await fixture.Resources.DisposeAsync();
        Assert.Equal(new[] { "transaction", "context", "validation-context", "physical/read-use" }, fixture.Events);
        Assert.True(fixture.Physical.Closed);
        Assert.Empty(fixture.Retained);
    }

    [Fact]
    public async Task Pending_context_close_is_joined_before_physical_even_without_an_exception()
    {
        var fixture = new Fixture();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Context.Wait = release.Task;
        Task closing = fixture.Resources.DisposeAsync().AsTask();
        await fixture.Context.Entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        Assert.False(closing.IsCompleted);
        Assert.Equal(0, fixture.Physical.Calls);
        Assert.Same(fixture.Context, fixture.Resources.Context);
        release.SetResult();
        await closing.WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "transaction", "context", "validation-context", "physical/read-use" }, fixture.Events);
    }

    [Fact]
    public async Task Early_validation_context_unknown_close_keeps_the_already_open_physical_use()
    {
        var fixture = new Fixture();
        fixture.Resources.Transaction = null;
        fixture.Resources.Context = null;
        fixture.Validation.Failure = new IOException("supplied initial validation-context failure");
        await Assert.ThrowsAsync<ComicException>(() => fixture.Resources.ClosePreservingFailureAsync(null).AsTask());
        Assert.Same(fixture.Validation, fixture.Resources.ValidationContext);
        Assert.Same(fixture.Physical, fixture.Resources.Physical);
        Assert.Equal(0, fixture.Physical.Calls);
        Assert.Contains(fixture.Resources, fixture.Retained);
    }

    [Fact]
    public async Task Body_primary_and_commit_uncertainty_survive_cleanup_cancellation()
    {
        var fixture = new Fixture();
        var primary = new IOException("supplied commit acknowledgement loss");
        var cleanup = new OperationCanceledException("supplied transaction close unknown");
        fixture.Resources.CommitStarted();
        fixture.Transaction.Failure = cleanup;
        Exception? observed = await Record.ExceptionAsync(async () =>
        {
            try { throw primary; }
            finally { await fixture.Resources.ClosePreservingFailureAsync(primary); }
        });
        Assert.Same(primary, observed);
        Assert.Equal("Unknown", primary.Data[EfComicReadingStore.ReconciliationResources.CommitKnowledgeKey]);
        IReadOnlyList<Exception> failures = Assert.IsAssignableFrom<IReadOnlyList<Exception>>(
            primary.Data[EfComicReadingStore.ReconciliationResources.CleanupFailuresKey]);
        Assert.Same(cleanup, Assert.Single(failures));
        Assert.Equal(0, fixture.Physical.Calls);
        fixture.Transaction.Failure = null;
        await fixture.Resources.DisposeAsync();
        Assert.Equal("Unknown", fixture.Resources.CommitKnowledge);
    }

    [Fact]
    public async Task Acknowledged_commit_remains_committed_when_db_close_fails_and_after_owned_retry()
    {
        var fixture = new Fixture();
        var applied = new ComicWriteResult(ComicWriteStatus.Applied, null); // Supplied acknowledgement, not a real transaction.
        fixture.Resources.CommitStarted();
        fixture.Resources.CommitAcknowledged(applied);
        var cleanup = new IOException("supplied post-commit context close unknown");
        fixture.Context.Failure = cleanup;
        ComicException failure = await Assert.ThrowsAsync<ComicException>(() => fixture.Resources.ClosePreservingFailureAsync(null).AsTask());
        Assert.Same(cleanup, failure.InnerException);
        Assert.Equal("Committed", failure.Data[EfComicReadingStore.ReconciliationResources.CommitKnowledgeKey]);
        Assert.Same(applied, failure.Data[EfComicReadingStore.ReconciliationResources.CommittedResultKey]);
        Assert.Equal(0, fixture.Physical.Calls);
        fixture.Context.Failure = null;
        await fixture.Resources.DisposeAsync();
        Assert.Equal("Committed", fixture.Resources.CommitKnowledge);
        Assert.Same(applied, fixture.Resources.CommittedResult);
        Assert.Empty(fixture.Retained);
    }

    private sealed class Fixture
    {
        public readonly List<string> Events = [];
        public readonly HashSet<IAsyncDisposable> Retained = new(ReferenceEqualityComparer.Instance);
        public readonly Resource Transaction, Context, Validation, Physical;
        public readonly EfComicReadingStore.ReconciliationResources Resources;
        public Fixture()
        {
            Transaction = new("transaction", Events); Context = new("context", Events);
            Validation = new("validation-context", Events); Physical = new("physical/read-use", Events);
            Resources = new(value => Retained.Add(value), value => Retained.Remove(value))
            { Transaction = Transaction, Context = Context, ValidationContext = Validation, Physical = Physical };
        }
        public Resource ByName(string name) => name switch
        { "transaction" => Transaction, "context" => Context, "validation-context" => Validation, _ => throw new ArgumentOutOfRangeException(nameof(name)) };
    }
    private sealed class Resource(string name, List<string> events) : IAsyncDisposable
    {
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Exception? Failure;
        public Task? Wait;
        public bool Closed;
        public int Calls;
        public async ValueTask DisposeAsync()
        {
            Calls++; Entered.TrySetResult();
            if (Wait is not null) await Wait;
            if (Failure is not null) throw Failure;
            if (!Closed) { Closed = true; events.Add(name); }
        }
    }
}
