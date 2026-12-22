using System.Runtime.ExceptionServices;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Settings;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Infrastructure.Persistence;

/// <summary>
/// Creates a blank database only inside the newly returned initializer lease.
/// No constructor I/O, production factory, Host, worker, legacy root or adoption.
/// Optional command interception is a labelled fault-fixture seam, not a UI option.
/// </summary>
public sealed class ManagedSpaceCreationService : IManagedSpaceCreationService
{
    private readonly IManagedSpaceCreator _creator;
    private readonly IRootIdentityProbe _probe;
    private readonly DbCommandInterceptor? _commandInterceptorForFixture;
    private static readonly string[] Roles =
    [
        SpaceDescriptorContract.DatabaseDirectory, SpaceDescriptorContract.InboxDirectory,
        SpaceDescriptorContract.LibraryDirectory, SpaceDescriptorContract.WorkDirectory,
        SpaceDescriptorContract.LogsDirectory, SpaceDescriptorContract.SoftwareDirectory,
        SpaceDescriptorContract.CacheDirectory
    ];

    public ManagedSpaceCreationService(IManagedSpaceCreator creator,
        IRootIdentityProbe? rootIdentityProbe = null, DbCommandInterceptor? commandInterceptorForFixture = null)
    {
        _creator = creator ?? throw new ArgumentNullException(nameof(creator));
        _probe = rootIdentityProbe ?? new Win32RootIdentityResolver();
        _commandInterceptorForFixture = commandInterceptorForFixture;
    }

    public async Task<ManagedSpaceCreationResult> CreateAsync(
        ManagedSpaceCreationRequest request, CancellationToken cancellationToken)
    {
        var state = new Progress();
        IRootClaimLease? lease = null;
        AppDataPaths? paths = null;
        Exception? primary = null;
        var cleanup = new List<Exception>();
        try
        {
            ArgumentNullException.ThrowIfNull(request);
            cancellationToken.ThrowIfCancellationRequested();
            if (request.NamespaceIntent is not (ManagedSpaceNamespaceIntent.ExistingNamespace
                or ManagedSpaceNamespaceIntent.BootstrapNewNamespace))
                throw new ArgumentException("space.creation.explicit_namespace_intent_required");
            if (string.IsNullOrWhiteSpace(request.ParentDirectory)
                || !Path.IsPathFullyQualified(request.ParentDirectory))
                throw new ArgumentException("space.creation.absolute_parent_required");
            OwnedSpaceDirectory.RequireLeaf(request.DirectoryName);
            var template = new SpaceDescriptor(new SpaceId(Guid.NewGuid()), request.DisplayName);

            state.Phase = ManagedSpaceCreationPhase.CreateSpace;
            state.Registration = ManagedSpaceRegistrationState.Unknown;
            lease = request.NamespaceIntent == ManagedSpaceNamespaceIntent.ExistingNamespace
                ? await _creator.CreateManagedAsync(template, request.ParentDirectory, request.DirectoryName,
                    RootWriterBoundary.CooperatingManagedWritersOnly, cancellationToken)
                : await _creator.BootstrapAndCreateManagedAsync(template, request.ParentDirectory, request.DirectoryName,
                    RootWriterBoundary.CooperatingManagedWritersOnly, cancellationToken);
            if (lease is null) throw new InvalidOperationException("space.creation.initializer_lease_missing");
            state.Registration = ManagedSpaceRegistrationState.Committed;
            state.LeaseReleased = false;
            SpaceContext spaceContext = lease.Context
                ?? throw new InvalidDataException("space.creation.initializer_context_missing");
            state.Context = spaceContext;
            state.Phase = ManagedSpaceCreationPhase.VerifySpace;
            cancellationToken.ThrowIfCancellationRequested();
            if (spaceContext.SpaceId == template.SpaceId
                || spaceContext.Descriptor.DisplayName != template.DisplayName)
                throw new InvalidDataException("space.creation.actual_target_mismatch");
            string root = spaceContext.DataRoot.CanonicalPath;
            paths = new(root, Path.Combine(root, SpaceDescriptorContract.DatabaseRelativePath.Replace('/', Path.DirectorySeparatorChar)),
                Path.Combine(root, SpaceDescriptorContract.LogsDirectory), Path.Combine(root, SpaceDescriptorContract.WorkDirectory));
            ManagedSpaceDirectorySettingsBoundary.RequireMatchingPaths(paths, lease);
            RootIdentitySnapshot parent = RetainProbe(request.ParentDirectory, state);
            RootIdentitySnapshot actual = RetainProbe(root, state);
            if (actual.Identity != spaceContext.DataRoot.Identity || actual.Identity == parent.Identity
                || !actual.AncestorIdentities.Contains(parent.Identity)
                || !SamePath(actual.CanonicalPath, root)
                || !SamePath(root, Path.Combine(parent.CanonicalPath, request.DirectoryName)))
                throw new InvalidDataException("space.creation.physical_target_mismatch");
            state.RootVerified = true;
            state.Owned.Add(root);
            string descriptorPath = Path.Combine(root, SpaceDescriptorContract.RelativeFileName);
            byte[] descriptorBytes = SpaceRegistryFile.ReadFile(descriptorPath, SpaceDescriptorContract.MaximumByteLength);
            if (descriptorBytes.Length > SpaceDescriptorContract.MaximumByteLength
                || SpaceDescriptorCodec.Deserialize(descriptorBytes) != spaceContext.Descriptor
                || SpaceDescriptorCodec.ComputeRawSha256(descriptorBytes) != spaceContext.DescriptorSha256)
                throw new InvalidDataException("space.creation.descriptor_changed");
            state.Owned.Add(descriptorPath);
            RequireIncomplete(spaceContext);
            state.Initialization = ManagedSpaceInitializationState.Incomplete;
            state.Owned.Add(Path.Combine(root, SpaceCreationIntent.FileName));
            foreach (string role in Roles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string path = Path.Combine(root, role);
                RootIdentitySnapshot directory = RetainProbe(path, state);
                if (directory.Identity == actual.Identity || !directory.AncestorIdentities.Contains(actual.Identity)
                    || !SamePath(directory.CanonicalPath, path))
                    throw new InvalidDataException("space.creation.physical_role_mismatch");
                state.Owned.Add(path);
            }
            var requestedFolders = new LibraryFolders(Path.Combine(root, SpaceDescriptorContract.InboxDirectory),
                Path.Combine(root, SpaceDescriptorContract.LibraryDirectory), paths.DefaultWorkDirectory);
            var boundary = new ManagedSpaceDirectorySettingsBoundary(lease, _probe);
            DirectorySettingsBoundaryCheck check = boundary.Check(requestedFolders, cancellationToken);
            state.Guards.Add(check);
            if (!check.Result.Succeeded || check.Result.Folders is null)
                throw new ManagedDirectorySettingsException(check.Result.Errors.First());
            RequireEmpty(root, paths.DatabasePath);

            state.Phase = ManagedSpaceCreationPhase.CreateDatabase;
            cancellationToken.ThrowIfCancellationRequested();
            var file = new FileStream(paths.DatabasePath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            state.Writers.Add(file);
            state.WritersClosed = false;
            state.Owned.Add(paths.DatabasePath);
            file.Flush(flushToDisk: true);
            state.Phase = ManagedSpaceCreationPhase.CloseDatabase;
            await CloseForCompletionAsync(state, cleanup);
            state.Phase = ManagedSpaceCreationPhase.CreateDatabase;
            var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = paths.DatabasePath, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
            state.Writers.Add(connection);
            state.WritersClosed = false;
            ControlledReparseGuard.RejectPath(root, paths.DatabasePath, includeCandidate: true);
            await connection.OpenAsync(cancellationToken);
            var options = new DbContextOptionsBuilder<MediaDesktopDbContext>().UseSqlite(connection);
            if (_commandInterceptorForFixture is not null) options.AddInterceptors(_commandInterceptorForFixture);
            var context = new MediaDesktopDbContext(options.Options);
            state.Writers.Add(context);
            state.Phase = ManagedSpaceCreationPhase.MigrateDatabase;
            await context.Database.MigrateAsync(cancellationToken);
            state.Phase = ManagedSpaceCreationPhase.ConfigureSettings;
            LibraryFolders folders = check.Result.Folders;
            context.AppSettings.Add(new AppSettingsRow
            {
                InboxDirectory = folders.InboxDirectory, LibraryDirectory = folders.LibraryDirectory,
                WorkDirectory = folders.WorkDirectory, AutoScanEnabled = false, PageRefreshEnabled = false,
                AutoScanIntervalSeconds = RefreshSchedule.DefaultIntervalSeconds,
                PageRefreshIntervalSeconds = RefreshSchedule.DefaultIntervalSeconds, UpdatedAtUtc = DateTimeOffset.UtcNow
            });
            await context.SaveChangesAsync(cancellationToken);
            state.Phase = ManagedSpaceCreationPhase.CloseDatabase;
            await CloseForCompletionAsync(state, cleanup);
            if (state.WritersClosed != true) throw new IOException("space.creation.database_close_unconfirmed");
            state.Phase = ManagedSpaceCreationPhase.CompleteInitialization;
            cancellationToken.ThrowIfCancellationRequested();
            await _creator.CompleteInitializationAsync(lease, cancellationToken);
            state.Initialization = ObserveInitialization(state);
            if (state.Initialization != ManagedSpaceInitializationState.Ready)
                throw new InvalidDataException("space.creation.ready_not_observed");
        }
        catch (Exception exception)
        {
            primary = exception;
            if (state.Phase == ManagedSpaceCreationPhase.CreateSpace && FindCreationReceipt(exception) is { } creation)
            {
                state.Registration = creation.RegistrationCommitted switch
                { true => ManagedSpaceRegistrationState.Committed, false => ManagedSpaceRegistrationState.NotCommitted,
                    _ => ManagedSpaceRegistrationState.Unknown };
                state.Owned.AddRange(creation.KnownOwnedPaths);
            }
            if (state.RootVerified) state.Initialization = ObserveInitialization(state);
        }

        void CleanupFailure(Exception exception, ManagedSpaceCreationPhase phase)
        {
            if (primary is null) { primary = exception; state.Phase = phase; }
            else cleanup.Add(exception);
        }
        foreach (Exception exception in await CloseWritersAsync(state))
            CleanupFailure(exception, ManagedSpaceCreationPhase.CloseDatabase);
        for (int index = state.Guards.Count - 1; index >= 0; index--)
        {
            try { state.Guards[index].Dispose(); }
            catch (Exception exception) { CleanupFailure(exception, ManagedSpaceCreationPhase.ReleaseGuards); }
        }
        if (lease is not null)
        {
            try { await lease.DisposeAsync(); state.LeaseReleased = true; }
            catch (Exception exception)
            { state.LeaseReleased = null; CleanupFailure(exception, ManagedSpaceCreationPhase.ReleaseLease); }
        }
        if (primary is not null)
            throw new ManagedSpaceCreationServiceException(IsPrimaryCancellation(primary)
                ? "space.creation.cancelled" : "space.creation.failed", state.Facts(false), primary, cleanup);
        state.Phase = ManagedSpaceCreationPhase.Ready;
        return new ManagedSpaceCreationResult(state.Context!, paths!, state.Facts(true));
    }

    private RootIdentitySnapshot RetainProbe(string path, Progress state)
    {
        RootIdentityProbeResult result = _probe.Probe(path);
        state.Guards.Add(result);
        if (result.State != RootIdentityProbeState.VerifiedExistingDirectory
            || result.Handle is not { Snapshot.AncestryVerified: true } handle)
            throw new InvalidDataException("space.creation.identity_unknown", result.Error);
        return handle.Snapshot;
    }

    private static void RequireIncomplete(SpaceContext context)
    {
        try { SpaceCreationIntent.RequireReady(context); }
        catch (SpaceInitializationException exception) when (exception.Code == "space.initialization_incomplete") { return; }
        throw new InvalidDataException("space.creation.already_initialized");
    }

    private static ManagedSpaceInitializationState ObserveInitialization(Progress state)
    {
        try { SpaceCreationIntent.RequireReady(state.Context!); return ManagedSpaceInitializationState.Ready; }
        catch (SpaceInitializationException exception) when (exception.Code == "space.initialization_incomplete")
        { return ManagedSpaceInitializationState.Incomplete; }
        catch (Exception exception) { state.ObservationFailure = exception; return ManagedSpaceInitializationState.Unknown; }
    }

    private static void RequireEmpty(string root, string databasePath)
    {
        if (File.Exists(databasePath) || Directory.Exists(databasePath))
            throw new IOException("space.creation.database_already_exists");
        var allowed = new HashSet<string>(Roles.Append(SpaceDescriptorContract.RelativeFileName)
            .Append(SpaceCreationIntent.FileName), StringComparer.OrdinalIgnoreCase);
        if (Directory.EnumerateFileSystemEntries(root).Any(path => !allowed.Contains(Path.GetFileName(path)))
            || Roles.Any(role => Directory.EnumerateFileSystemEntries(Path.Combine(root, role)).Any()))
            throw new InvalidDataException("space.creation.unknown_content");
    }

    private static bool SamePath(string first, string second) => StringComparer.OrdinalIgnoreCase.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)));

    private static bool IsPrimaryCancellation(Exception failure)
    {
        if (failure is OperationCanceledException) return true;
        if (failure is not ManagedSpaceCreationException) return false;
        Exception? cause = failure;
        while (cause is not null)
        {
            if (cause is ManagedSpaceCreationException receipt) cause = receipt.InnerException;
            else if (cause is AggregateException aggregate && aggregate.InnerExceptions.Count > 0)
                // The creator puts its primary failure first; later entries are cleanup.
                cause = aggregate.InnerExceptions[0];
            else return cause is OperationCanceledException;
        }
        return false;
    }

    private static ManagedSpaceCreationException? FindCreationReceipt(Exception exception)
    {
        if (exception is ManagedSpaceCreationException creation) return creation;
        if (exception is AggregateException aggregate)
        {
            foreach (Exception inner in aggregate.InnerExceptions)
                if (FindCreationReceipt(inner) is { } found) return found;
        }
        return exception.InnerException is { } cause ? FindCreationReceipt(cause) : null;
    }

    private static async Task CloseForCompletionAsync(Progress state, List<Exception> cleanup)
    {
        List<Exception> failures = await CloseWritersAsync(state);
        if (failures.Count == 0) return;
        cleanup.AddRange(failures.Skip(1));
        ExceptionDispatchInfo.Capture(failures[0]).Throw();
    }

    private static async Task<List<Exception>> CloseWritersAsync(Progress state)
    {
        var failures = new List<Exception>();
        if (state.Writers.Count == 0) return failures;
        for (int index = state.Writers.Count - 1; index >= 0; index--)
        {
            try
            {
                IAsyncDisposable writer = state.Writers[index];
                await writer.DisposeAsync();
                if (writer is SqliteConnection connection && connection.State != System.Data.ConnectionState.Closed)
                    throw new IOException("space.creation.connection_close_unconfirmed");
                if (writer is FileStream file && file.CanWrite)
                    throw new IOException("space.creation.file_close_unconfirmed");
            }
            catch (Exception exception) { failures.Add(exception); }
        }
        state.Writers.Clear();
        state.WritersClosed = failures.Count == 0 ? true : null;
        return failures;
    }

    private sealed class Progress
    {
        public ManagedSpaceCreationPhase Phase = ManagedSpaceCreationPhase.ValidateRequest;
        public ManagedSpaceRegistrationState Registration = ManagedSpaceRegistrationState.NotCommitted;
        public ManagedSpaceInitializationState Initialization = ManagedSpaceInitializationState.Unknown;
        public SpaceContext? Context;
        public bool RootVerified;
        public bool? WritersClosed = true;
        public bool? LeaseReleased;
        public Exception? ObservationFailure;
        public List<string> Owned { get; } = [];
        public List<IDisposable> Guards { get; } = [];
        public List<IAsyncDisposable> Writers { get; } = [];
        public ManagedSpaceCreationFacts Facts(bool ready) => new(Phase, Registration, Initialization, ready,
            Context, WritersClosed, LeaseReleased, Array.AsReadOnly(Owned.Distinct(StringComparer.OrdinalIgnoreCase).ToArray()), ObservationFailure);
    }
}
