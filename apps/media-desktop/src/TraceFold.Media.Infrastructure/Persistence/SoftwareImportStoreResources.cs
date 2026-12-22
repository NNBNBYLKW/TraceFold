using System.Runtime.ExceptionServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Persistence;

/// <summary>
/// Closes one software-import Store operation without discarding an uncertain
/// transaction/context. Parent context close is not attempted until the
/// transaction close has completed successfully.
/// </summary>
internal sealed class SoftwareImportStoreResources :
    IAsyncDisposable,
    ISoftwarePublicationCloseAcknowledgement
{
    private readonly SemaphoreSlim _close = new(1, 1);
    private IAsyncDisposable? _transaction;
    private IAsyncDisposable? _context;
    private volatile bool _closeConfirmed;
    private Exception? _firstCloseFailure;

    public SoftwareImportStoreResources(MediaDesktopDbContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    internal SoftwareImportStoreResources(
        IAsyncDisposable context,
        IAsyncDisposable? transaction = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _transaction = transaction;
    }

    public bool SoftwarePublicationCloseConfirmed => _closeConfirmed;

    public bool TransactionCommitAttempted { get; private set; }

    public bool TransactionCommitConfirmed { get; private set; }

    public bool KnownCommitConfirmed { get; private set; }

    public IDbContextTransaction Transaction =>
        _transaction as IDbContextTransaction
        ?? throw new InvalidOperationException(
            "software.import.db_transaction_missing");

    internal Exception? FirstCloseFailure => _firstCloseFailure;

    public async Task<IDbContextTransaction> BeginTransactionAsync(
        MediaDesktopDbContext context,
        CancellationToken cancellationToken)
    {
        if (!ReferenceEquals(context, _context))
            throw new InvalidOperationException(
                "software.import.db_context_owner_mismatch");
        if (_transaction is not null)
            throw new InvalidOperationException(
                "software.import.db_transaction_already_attached");

        IDbContextTransaction transaction =
            await context.Database.BeginTransactionAsync(cancellationToken);
        _transaction = transaction;
        return transaction;
    }

    public void MarkTransactionCommitAttempted() =>
        TransactionCommitAttempted = true;

    public void MarkKnownCommitConfirmed() =>
        KnownCommitConfirmed = true;

    public void MarkTransactionCommitted()
    {
        TransactionCommitAttempted = true;
        TransactionCommitConfirmed = true;
        KnownCommitConfirmed = true;
    }

    public async ValueTask DisposeAsync()
    {
        if (_closeConfirmed) return;
        await _close.WaitAsync();
        try
        {
            if (_closeConfirmed) return;
            if (_firstCloseFailure is not null)
            {
                ExceptionDispatchInfo
                    .Capture(_firstCloseFailure)
                    .Throw();
            }
            try
            {
                if (_transaction is not null)
                {
                    IAsyncDisposable transaction = _transaction;
                    await transaction.DisposeAsync();
                    _transaction = null;
                }
                if (_context is not null)
                {
                    IAsyncDisposable context = _context;
                    await context.DisposeAsync();
                    _context = null;
                }
                _closeConfirmed =
                    _transaction is null && _context is null;
            }
            catch (Exception error)
            {
                _firstCloseFailure ??= error;
                throw;
            }
        }
        finally
        {
            _close.Release();
        }
    }
}
