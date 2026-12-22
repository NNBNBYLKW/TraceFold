using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Persistence;

/// <summary>
/// Pure close-chain definitions. These do not open a database or publication.
/// </summary>
public sealed class SoftwareImportStoreResourcesTests
{
    [Fact]
    public async Task Fresh_close_acknowledges_only_after_transaction_then_context()
    {
        var transaction = new CountingDisposable();
        var context = new CountingDisposable();
        var resources = new SoftwareImportStoreResources(
            context,
            transaction);

        await resources.DisposeAsync();

        Assert.True(
            resources.SoftwarePublicationCloseConfirmed);
        Assert.Equal(1, transaction.Attempts);
        Assert.Equal(1, context.Attempts);

        await resources.DisposeAsync();
        Assert.Equal(1, transaction.Attempts);
        Assert.Equal(1, context.Attempts);
    }

    [Fact]
    public async Task Transaction_close_unknown_retains_same_child_and_blocks_context_close()
    {
        var transaction = new FailOnceDisposable();
        var context = new CountingDisposable();
        var resources = new SoftwareImportStoreResources(
            context,
            transaction);
        resources.MarkTransactionCommitted();

        InvalidOperationException first =
            await Assert.ThrowsAsync<InvalidOperationException>(
                async () => await resources.DisposeAsync());

        Assert.Same(
            first,
            resources.FirstCloseFailure);
        Assert.False(
            resources.SoftwarePublicationCloseConfirmed);
        Assert.True(
            resources.TransactionCommitConfirmed);
        Assert.Equal(1, transaction.Attempts);
        Assert.Equal(0, context.Attempts);

        InvalidOperationException second =
            await Assert.ThrowsAsync<InvalidOperationException>(
                async () => await resources.DisposeAsync());

        Assert.Same(first, second);
        Assert.False(
            resources.SoftwarePublicationCloseConfirmed);
        Assert.Equal(1, transaction.Attempts);
        Assert.Equal(0, context.Attempts);
    }

    [Fact]
    public async Task Context_close_unknown_does_not_reverse_close_completed_transaction()
    {
        var transaction = new CountingDisposable();
        var context = new FailOnceDisposable();
        var resources = new SoftwareImportStoreResources(
            context,
            transaction);

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await resources.DisposeAsync());

        Assert.False(
            resources.SoftwarePublicationCloseConfirmed);
        Assert.Equal(1, transaction.Attempts);
        Assert.Equal(1, context.Attempts);

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await resources.DisposeAsync());

        Assert.False(
            resources.SoftwarePublicationCloseConfirmed);
        Assert.Equal(1, transaction.Attempts);
        Assert.Equal(1, context.Attempts);
    }

    [Fact]
    public async Task Known_committed_receipt_and_transaction_commit_are_separate_facts()
    {
        var transaction = new FailOnceDisposable();
        var context = new CountingDisposable();
        var resources = new SoftwareImportStoreResources(
            context,
            transaction);
        resources.MarkKnownCommitConfirmed();

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await resources.DisposeAsync());

        Assert.True(resources.KnownCommitConfirmed);
        Assert.False(resources.TransactionCommitAttempted);
        Assert.False(resources.TransactionCommitConfirmed);
        Assert.False(
            resources.SoftwarePublicationCloseConfirmed);

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await resources.DisposeAsync());
        Assert.False(
            resources.SoftwarePublicationCloseConfirmed);
    }

    [Fact]
    public void Close_unknown_returns_the_same_db_holder_without_downgrading_commit()
    {
        var context = new CountingDisposable();
        var transaction = new CountingDisposable();
        var resources = new SoftwareImportStoreResources(
            context,
            transaction);
        resources.MarkTransactionCommitted();
        var closeFailure =
            new InvalidOperationException("close fault");

        SoftwareImportException error =
            Assert.Throws<SoftwareImportException>(() =>
                EfSoftwareImportStore.ThrowCloseUnknown(
                    SoftwareImportPhase.Commit,
                    resources,
                    primary: null,
                    operation: null,
                    closeFailure: closeFailure));

        Assert.Equal(
            SoftwareImportCode.CleanupUnknown,
            error.Code);
        Assert.Equal(
            SoftwareImportCommitKnowledge.Confirmed,
            error.CommitKnowledge);
        Assert.Same(resources, error.RetainedResource);
        Assert.Same(
            closeFailure,
            Assert.Single(error.CleanupFailures));
    }

    private class CountingDisposable : IAsyncDisposable
    {
        public int Attempts { get; private set; }

        public ValueTask DisposeAsync()
        {
            Attempts++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FailOnceDisposable : CountingDisposable, IAsyncDisposable
    {
        ValueTask IAsyncDisposable.DisposeAsync()
        {
            base.DisposeAsync().GetAwaiter().GetResult();
            if (Attempts == 1)
            {
                throw new InvalidOperationException(
                    "controlled close fault");
            }
            return ValueTask.CompletedTask;
        }
    }
}
