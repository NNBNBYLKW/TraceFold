using System.Data.Common;
using System.Reflection;
using System.Security.Principal;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Persistence;

// Real SQLite/filesystem, supplied identity/creator evidence: not native ownership proof.
[Trait("Effects", "OwnedFilesystemSqliteWithFakeCreator")]
public sealed class ManagedSpaceCreationServiceTests
{
    [Theory]
    [InlineData(ManagedSpaceNamespaceIntent.ExistingNamespace)]
    [InlineData(ManagedSpaceNamespaceIntent.BootstrapNewNamespace)]
    public async Task Fresh_database_uses_actual_id_and_closes_before_complete_and_dispose(
        ManagedSpaceNamespaceIntent intent)
    {
        var fixture = new BlankSpaceFixture();
        var service = new ManagedSpaceCreationService(fixture, fixture,
            new CreationCommands(fixture.Events));
        Assert.Empty(fixture.Events);
        Assert.Equal(0, fixture.ProbeCalls);

        ManagedSpaceCreationResult result = await service.CreateAsync(
            fixture.Request(intent), TestContext.Current.CancellationToken);

        Assert.True(result.Ready);
        Assert.Equal(fixture.Context!.SpaceId, result.SpaceId);
        Assert.NotEqual(fixture.TemplateId, result.SpaceId);
        Assert.Equal(intent, fixture.ReceivedIntent);
        Assert.Equal(ManagedSpaceRegistrationState.Committed, result.Facts.RegistrationState);
        Assert.True(result.Facts.DatabaseWritersClosed);
        Assert.True(result.Facts.LeaseReleased);
        Assert.True(fixture.Events.IndexOf("create") < fixture.Events.IndexOf("migrate"));
        Assert.True(fixture.Events.IndexOf("migrate") < fixture.Events.IndexOf("settings"));
        Assert.True(fixture.Events.IndexOf("settings") < fixture.Events.IndexOf("db-closed"));
        Assert.True(fixture.Events.IndexOf("db-closed") < fixture.Events.IndexOf("complete"));
        Assert.True(fixture.Events.IndexOf("complete") < fixture.Events.IndexOf("dispose"));
        Assert.Equal(0, fixture.LiveHandles);
        await AssertDatabaseAsync(result, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Existing_database_is_not_overwritten_or_claimed_as_service_created()
    {
        var fixture = new BlankSpaceFixture { ExistingDatabase = true };
        ManagedSpaceCreationServiceException failure = await Assert.ThrowsAsync<ManagedSpaceCreationServiceException>(
            () => new ManagedSpaceCreationService(fixture, fixture).CreateAsync(
                fixture.Request(), TestContext.Current.CancellationToken));

        Assert.False(failure.Facts.Ready);
        Assert.Equal(ManagedSpaceRegistrationState.Committed, failure.Facts.RegistrationState);
        Assert.DoesNotContain("complete", fixture.Events);
        Assert.Equal("existing database bytes", File.ReadAllText(fixture.DatabasePath));
        Assert.DoesNotContain(fixture.DatabasePath, failure.Facts.KnownOwnedPaths);
        Assert.True(failure.Facts.LeaseReleased);
    }

    [Fact]
    public async Task Unknown_role_content_is_preserved_and_rejected()
    {
        var fixture = new BlankSpaceFixture { UnknownContent = true };
        ManagedSpaceCreationServiceException failure = await Assert.ThrowsAsync<ManagedSpaceCreationServiceException>(
            () => new ManagedSpaceCreationService(fixture, fixture).CreateAsync(
                fixture.Request(), TestContext.Current.CancellationToken));

        Assert.False(failure.Facts.Ready);
        Assert.False(File.Exists(fixture.DatabasePath));
        Assert.DoesNotContain("complete", fixture.Events);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "library", "unknown.bin")));
    }

    [Fact]
    public async Task Unknown_database_role_identity_blocks_database_creation()
    {
        var fixture = new BlankSpaceFixture { UnknownDatabaseIdentity = true };
        ManagedSpaceCreationServiceException failure = await Assert.ThrowsAsync<ManagedSpaceCreationServiceException>(
            () => new ManagedSpaceCreationService(fixture, fixture).CreateAsync(
                fixture.Request(), TestContext.Current.CancellationToken));

        Assert.False(failure.Facts.Ready);
        Assert.False(File.Exists(fixture.DatabasePath));
        Assert.DoesNotContain("complete", fixture.Events);
        Assert.True(failure.Facts.LeaseReleased);
        Assert.Equal(0, fixture.LiveHandles);
    }

    [Theory]
    [InlineData("migrate")]
    [InlineData("settings")]
    public async Task Database_failure_keeps_primary_and_incomplete_registration(string phase)
    {
        var fixture = new BlankSpaceFixture();
        var commands = new CreationCommands(fixture.Events) { FailAt = phase };
        ManagedSpaceCreationServiceException failure = await Assert.ThrowsAsync<ManagedSpaceCreationServiceException>(
            () => new ManagedSpaceCreationService(fixture, fixture, commands).CreateAsync(
                fixture.Request(), TestContext.Current.CancellationToken));

        Assert.Same(commands.Failure, failure.PrimaryFailure.GetBaseException());
        Assert.False(failure.Facts.Ready);
        Assert.Equal(ManagedSpaceInitializationState.Incomplete, failure.Facts.InitializationState);
        Assert.Equal(ManagedSpaceRegistrationState.Committed, failure.Facts.RegistrationState);
        Assert.True(failure.Facts.DatabaseWritersClosed);
        Assert.True(failure.Facts.LeaseReleased);
        Assert.Contains(fixture.DatabasePath, failure.Facts.KnownOwnedPaths);
        Assert.DoesNotContain("complete", fixture.Events);
        using var exclusive = new FileStream(fixture.DatabasePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Complete_failure_does_not_return_ready_and_preserves_observed_publication(bool publishFirst)
    {
        var fixture = new BlankSpaceFixture { FailComplete = true, PublishBeforeCompleteFailure = publishFirst };
        ManagedSpaceCreationServiceException failure = await Assert.ThrowsAsync<ManagedSpaceCreationServiceException>(
            () => new ManagedSpaceCreationService(fixture, fixture).CreateAsync(
                fixture.Request(), TestContext.Current.CancellationToken));

        Assert.Same(fixture.CompleteFailure, failure.PrimaryFailure);
        Assert.False(failure.Facts.Ready);
        Assert.Equal(ManagedSpaceCreationPhase.CompleteInitialization, failure.Facts.Phase);
        Assert.Equal(ManagedSpaceRegistrationState.Committed, failure.Facts.RegistrationState);
        Assert.Equal(publishFirst ? ManagedSpaceInitializationState.Ready : ManagedSpaceInitializationState.Incomplete,
            failure.Facts.InitializationState);
        Assert.True(failure.Facts.DatabaseWritersClosed);
        Assert.True(failure.Facts.LeaseReleased);
    }

    [Fact]
    public async Task Lease_disposal_failure_preserves_ready_publication_but_is_not_success()
    {
        var fixture = new BlankSpaceFixture { FailDispose = true };
        ManagedSpaceCreationServiceException failure = await Assert.ThrowsAsync<ManagedSpaceCreationServiceException>(
            () => new ManagedSpaceCreationService(fixture, fixture).CreateAsync(
                fixture.Request(), TestContext.Current.CancellationToken));

        Assert.Same(fixture.DisposeFailure, failure.PrimaryFailure);
        Assert.False(failure.Facts.Ready);
        Assert.Equal(ManagedSpaceCreationPhase.ReleaseLease, failure.Facts.Phase);
        Assert.Equal(ManagedSpaceInitializationState.Ready, failure.Facts.InitializationState);
        Assert.Equal(ManagedSpaceRegistrationState.Committed, failure.Facts.RegistrationState);
        Assert.Null(failure.Facts.LeaseReleased);
    }

    [Fact]
    public async Task Cancellation_keeps_primary_and_independent_lease_cleanup_failure()
    {
        var fixture = new BlankSpaceFixture { FailDispose = true };
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var commands = new CreationCommands(fixture.Events) { CancelAtSettings = cancellation };
        ManagedSpaceCreationServiceException failure = await Assert.ThrowsAsync<ManagedSpaceCreationServiceException>(
            () => new ManagedSpaceCreationService(fixture, fixture, commands).CreateAsync(
                fixture.Request(), cancellation.Token));

        Assert.IsAssignableFrom<OperationCanceledException>(failure.PrimaryFailure);
        Assert.Equal("space.creation.cancelled", failure.Code);
        Assert.Contains(fixture.DisposeFailure, failure.CleanupFailures);
        Assert.True(failure.Facts.DatabaseWritersClosed);
        Assert.Null(failure.Facts.LeaseReleased);
        Assert.False(failure.Facts.Ready);
        Assert.DoesNotContain("complete", fixture.Events);
    }

    [Theory]
    [InlineData("cancel", false, true)]
    [InlineData("cancel-with-cleanup", null, true)]
    [InlineData("io-with-cancel-cleanup", true, false)]
    [InlineData("io-with-cancelled-caller", true, false)]
    public async Task Creator_shaped_receipt_classifies_only_its_primary_cause_and_retains_all_evidence(
        string shape, bool? committed, bool expectCancellation)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var cancelled = new OperationCanceledException("fixture.creator_cancelled", cancellation.Token);
        var io = new IOException("fixture.creator_io_failure");
        Exception cause = shape switch
        {
            "cancel" => cancelled,
            "cancel-with-cleanup" => new AggregateException("space.creation_owned_cleanup_failed", cancelled, io),
            "io-with-cancel-cleanup" => new AggregateException("space.creation_owned_cleanup_failed", io, cancelled),
            _ => io
        };
        string parent = Path.Combine(AppContext.BaseDirectory, "receipt-only-parent");
        string[] owned = [Path.Combine(parent, "blank"), Path.Combine(parent, "blank", "space.json")];
        // Instantiate the actual internal receipt type without changing creator
        // visibility. This supplied failure shape performs no Native/DB/FS work.
        ConstructorInfo constructor = typeof(ManagedSpaceCreationException).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic, null,
            [typeof(string), typeof(bool?), typeof(IEnumerable<string>), typeof(Exception)], null)
            ?? throw new InvalidOperationException("fixture.creator_receipt_constructor_changed");
        var receipt = (ManagedSpaceCreationException)constructor.Invoke(["owned_root_creation", committed, owned, cause]);
        var creator = new ReceiptFailureCreator(receipt, cancellation);

        ManagedSpaceCreationServiceException failure = await Assert.ThrowsAsync<ManagedSpaceCreationServiceException>(
            () => new ManagedSpaceCreationService(creator).CreateAsync(new("Receipt fixture", parent, "blank",
                ManagedSpaceNamespaceIntent.ExistingNamespace), cancellation.Token));

        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal(expectCancellation ? "space.creation.cancelled" : "space.creation.failed", failure.Code);
        Assert.Same(receipt, failure.PrimaryFailure);
        Assert.Same(cause, failure.PrimaryFailure.InnerException);
        Assert.Equal(committed, receipt.RegistrationCommitted);
        Assert.Equal(committed switch { true => ManagedSpaceRegistrationState.Committed,
            false => ManagedSpaceRegistrationState.NotCommitted, _ => ManagedSpaceRegistrationState.Unknown },
            failure.Facts.RegistrationState);
        Assert.Equal(owned, failure.Facts.KnownOwnedPaths);
        Assert.Equal(ManagedSpaceCreationPhase.CreateSpace, failure.Facts.Phase);
        Assert.False(failure.Facts.Ready);
        Assert.Equal(1, creator.Calls);
        if (cause is AggregateException aggregate)
        {
            Assert.Same(expectCancellation ? cancelled : io, aggregate.InnerExceptions[0]);
            Assert.Same(expectCancellation ? io : cancelled, aggregate.InnerExceptions[1]);
        }
    }

    [Fact]
    public async Task Unreceipted_creator_failure_is_unknown_and_never_falls_back_to_bootstrap()
    {
        var fixture = new BlankSpaceFixture { FailCreate = true };
        ManagedSpaceCreationServiceException failure = await Assert.ThrowsAsync<ManagedSpaceCreationServiceException>(
            () => new ManagedSpaceCreationService(fixture, fixture).CreateAsync(
                fixture.Request(), TestContext.Current.CancellationToken));

        Assert.Equal(ManagedSpaceNamespaceIntent.ExistingNamespace, fixture.ReceivedIntent);
        Assert.Equal(ManagedSpaceRegistrationState.Unknown, failure.Facts.RegistrationState);
        Assert.Empty(failure.Facts.KnownOwnedPaths);
        Assert.Equal(new[] { "create" }, fixture.Events);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("corrupt")]
    public async Task Missing_or_unknown_journal_does_not_mean_uninitialized(string journal)
    {
        var fixture = new BlankSpaceFixture { Journal = journal };
        ManagedSpaceCreationServiceException failure = await Assert.ThrowsAsync<ManagedSpaceCreationServiceException>(
            () => new ManagedSpaceCreationService(fixture, fixture).CreateAsync(
                fixture.Request(), TestContext.Current.CancellationToken));

        Assert.False(failure.Facts.Ready);
        Assert.Equal(ManagedSpaceInitializationState.Unknown, failure.Facts.InitializationState);
        Assert.False(File.Exists(fixture.DatabasePath));
        Assert.DoesNotContain("complete", fixture.Events);
        Assert.Equal(ManagedSpaceNamespaceIntent.ExistingNamespace, fixture.ReceivedIntent);
    }

    [Fact]
    public async Task Unknown_namespace_intent_is_rejected_before_creator()
    {
        var fixture = new BlankSpaceFixture();
        ManagedSpaceCreationServiceException failure = await Assert.ThrowsAsync<ManagedSpaceCreationServiceException>(
            () => new ManagedSpaceCreationService(fixture, fixture).CreateAsync(
                fixture.Request(ManagedSpaceNamespaceIntent.Unknown), TestContext.Current.CancellationToken));

        Assert.Equal(ManagedSpaceRegistrationState.NotCommitted, failure.Facts.RegistrationState);
        Assert.Empty(fixture.Events);
    }

    [Fact]
    public async Task Precancelled_request_preserves_cancellation_without_calling_creator()
    {
        var fixture = new BlankSpaceFixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();
        ManagedSpaceCreationServiceException failure = await Assert.ThrowsAsync<ManagedSpaceCreationServiceException>(
            () => new ManagedSpaceCreationService(fixture, fixture).CreateAsync(fixture.Request(), cancellation.Token));

        Assert.IsAssignableFrom<OperationCanceledException>(failure.PrimaryFailure);
        Assert.Equal(ManagedSpaceRegistrationState.NotCommitted, failure.Facts.RegistrationState);
        Assert.Empty(fixture.Events);
    }

    internal static async Task AssertDatabaseAsync(ManagedSpaceCreationResult result, CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = result.Paths.DatabasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        await connection.OpenAsync(cancellationToken);
        await using (var context = new MediaDesktopDbContext(new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(connection).Options))
        {
            Assert.Equal(context.Database.GetMigrations(), await context.Database.GetAppliedMigrationsAsync(cancellationToken));
        }
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT InboxDirectory, LibraryDirectory, WorkDirectory, AutoScanEnabled, page_refresh_enabled FROM app_settings WHERE Id=1";
        await using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        Assert.True(await reader.ReadAsync(cancellationToken));
        Assert.Equal(Path.Combine(result.Paths.RootDirectory, "inbox"), reader.GetString(0));
        Assert.Equal(Path.Combine(result.Paths.RootDirectory, "library"), reader.GetString(1));
        Assert.Equal(Path.Combine(result.Paths.RootDirectory, "work"), reader.GetString(2));
        Assert.Equal(0L, reader.GetInt64(3));
        Assert.Equal(0L, reader.GetInt64(4));
    }
}

internal sealed class ReceiptFailureCreator(ManagedSpaceCreationException receipt, CancellationTokenSource cancellation)
    : IManagedSpaceCreator
{
    public int Calls { get; private set; }
    public ValueTask<IRootClaimLease> CreateManagedAsync(SpaceDescriptor descriptor, string parentDirectory,
        string directoryName, RootWriterBoundary writerBoundary, CancellationToken cancellationToken)
    {
        Calls++;
        cancellation.Cancel();
        throw receipt;
    }
    public ValueTask<IRootClaimLease> BootstrapAndCreateManagedAsync(SpaceDescriptor descriptor, string parentDirectory,
        string directoryName, RootWriterBoundary writerBoundary, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("fixture.unexpected_bootstrap");
    public ValueTask CompleteInitializationAsync(IRootClaimLease lease, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("fixture.unexpected_complete");
}

[Trait("Effects", "OwnedFilesystemSqliteAndWindowsNative")]
public sealed class ManagedSpaceCreationServiceNativeTests
{
    [Fact]
    public async Task Real_creator_migrations_settings_and_ready_lease_can_be_opened_again()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("test.windows_native_scope_required");
        string parent = BlankSpaceFixture.NewOwnedParent();
        using WindowsIdentity user = WindowsIdentity.GetCurrent();
        var resolver = new Win32RootIdentityResolver();
        var creator = new JsonRootClaimCoordinator(new SpaceRegistryLocation(
            Path.Combine(parent, "registry"), user.User!.Value), resolver, Guid.NewGuid());
        var service = new ManagedSpaceCreationService(creator, resolver);

        ManagedSpaceCreationResult result = await service.CreateAsync(new("Native blank", parent, "blank",
            ManagedSpaceNamespaceIntent.BootstrapNewNamespace), TestContext.Current.CancellationToken);

        Assert.True(result.Ready);
        await ManagedSpaceCreationServiceTests.AssertDatabaseAsync(result, TestContext.Current.CancellationToken);
        await using IRootClaimLease reopened = await creator.AcquireAsync(new(result.Context,
            RootClaimOperation.OpenExistingSpace, RootWriterBoundary.CooperatingManagedWritersOnly, []),
            TestContext.Current.CancellationToken);
        Assert.Equal(result.SpaceId, reopened.Context.SpaceId);
    }

    [Fact]
    public async Task Existing_intent_never_bootstraps_missing_namespace()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("test.windows_native_scope_required");
        string parent = BlankSpaceFixture.NewOwnedParent();
        using WindowsIdentity user = WindowsIdentity.GetCurrent();
        string registry = Path.Combine(parent, "missing-registry");
        var resolver = new Win32RootIdentityResolver();
        var creator = new JsonRootClaimCoordinator(new SpaceRegistryLocation(registry, user.User!.Value), resolver, Guid.NewGuid());
        ManagedSpaceCreationServiceException failure = await Assert.ThrowsAsync<ManagedSpaceCreationServiceException>(
            () => new ManagedSpaceCreationService(creator, resolver).CreateAsync(new("Missing namespace", parent, "blank",
                ManagedSpaceNamespaceIntent.ExistingNamespace), TestContext.Current.CancellationToken));

        Assert.False(failure.Facts.Ready);
        Assert.Equal(ManagedSpaceRegistrationState.NotCommitted, failure.Facts.RegistrationState);
        Assert.False(Directory.Exists(registry));
        Assert.Empty(failure.Facts.KnownOwnedPaths);
    }
}

internal sealed class CreationCommands(List<string> events) : DbCommandInterceptor
{
    public string? FailAt { get; init; }
    public CancellationTokenSource? CancelAtSettings { get; init; }
    public IOException Failure { get; } = new("fixture.database.command_failure");
    private void Observe(DbCommand command, CancellationToken token)
    {
        Assert.Equal(SqliteOpenMode.ReadWrite, new SqliteConnectionStringBuilder(
            command.Connection?.ConnectionString ?? throw new InvalidOperationException("fixture.command_connection_missing")).Mode);
        string? phase = command.CommandText.Contains("INSERT INTO \"app_settings\"", StringComparison.OrdinalIgnoreCase)
            ? "settings" : command.CommandText.Contains("CREATE TABLE", StringComparison.OrdinalIgnoreCase) ? "migrate" : null;
        if (phase is null) return;
        events.Add(phase);
        if (phase == "settings" && CancelAtSettings is not null) { CancelAtSettings.Cancel(); token.ThrowIfCancellationRequested(); }
        if (phase == FailAt) throw Failure;
    }
    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    { Observe(command, cancellationToken); return ValueTask.FromResult(result); }
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    { Observe(command, cancellationToken); return ValueTask.FromResult(result); }
}

internal sealed class BlankSpaceFixture : IManagedSpaceCreator, IRootIdentityProbe
{
    public string Parent { get; } = NewOwnedParent();
    public string Root => Path.Combine(Parent, "blank");
    public string DatabasePath => Path.Combine(Root, "database", "space.db");
    public SpaceContext? Context { get; private set; }
    public SpaceId TemplateId { get; private set; }
    public ManagedSpaceNamespaceIntent ReceivedIntent { get; private set; }
    public List<string> Events { get; } = [];
    public int LiveHandles { get; private set; }
    public int ProbeCalls { get; private set; }
    public bool ExistingDatabase { get; init; }
    public bool UnknownContent { get; init; }
    public bool UnknownDatabaseIdentity { get; init; }
    public bool FailCreate { get; init; }
    public bool FailComplete { get; init; }
    public bool PublishBeforeCompleteFailure { get; init; }
    public bool FailDispose { get; init; }
    public string Journal { get; init; } = "incomplete";
    public IOException CompleteFailure { get; } = new("fixture.complete_failure");
    public IOException DisposeFailure { get; } = new("fixture.lease_disposal_failure");
    private readonly Dictionary<string, RootIdentitySnapshot> _identities = new(StringComparer.OrdinalIgnoreCase);
    private Lease? _lease;
    public ManagedSpaceCreationRequest Request(ManagedSpaceNamespaceIntent intent = ManagedSpaceNamespaceIntent.ExistingNamespace) =>
        new("Blank fixture", Parent, "blank", intent);
    public ValueTask<IRootClaimLease> CreateManagedAsync(SpaceDescriptor descriptor, string parentDirectory,
        string directoryName, RootWriterBoundary writerBoundary, CancellationToken cancellationToken) =>
        Create(descriptor, ManagedSpaceNamespaceIntent.ExistingNamespace);
    public ValueTask<IRootClaimLease> BootstrapAndCreateManagedAsync(SpaceDescriptor descriptor, string parentDirectory,
        string directoryName, RootWriterBoundary writerBoundary, CancellationToken cancellationToken) =>
        Create(descriptor, ManagedSpaceNamespaceIntent.BootstrapNewNamespace);
    private ValueTask<IRootClaimLease> Create(SpaceDescriptor template, ManagedSpaceNamespaceIntent intent)
    {
        Events.Add("create"); ReceivedIntent = intent; TemplateId = template.SpaceId;
        if (FailCreate) throw new IOException("fixture.unreceipted_creator_failure");
        Directory.CreateDirectory(Root);
        RootIdentity volume = Identity(1), parent = Identity(2), root = Identity(3);
        _identities[Parent] = new(parent, Parent, [volume], true);
        var rootSnapshot = new RootIdentitySnapshot(root, Root, [parent, volume], true);
        _identities[Root] = rootSnapshot;
        int identity = 4;
        foreach (string role in new[] { "database", "inbox", "library", "work", "logs", "software", "cache" })
        {
            string path = Directory.CreateDirectory(Path.Combine(Root, role)).FullName;
            _identities[path] = new(Identity(identity++), path, [root, parent, volume], true);
        }
        var descriptor = new SpaceDescriptor(new SpaceId(Guid.NewGuid()), template.DisplayName);
        byte[] bytes = SpaceDescriptorCodec.Serialize(descriptor);
        Context = new SpaceContext(descriptor, rootSnapshot, SpaceDescriptorCodec.ComputeRawSha256(bytes));
        _lease = new Lease(this, Context);
        File.WriteAllBytes(Path.Combine(Root, "space.json"), bytes);
        if (Journal != "missing") WriteJournal(Journal == "corrupt" ? "broken" : "incomplete");
        if (ExistingDatabase) File.WriteAllText(DatabasePath, "existing database bytes");
        if (UnknownContent) File.WriteAllText(Path.Combine(Root, "library", "unknown.bin"), "unknown");
        return ValueTask.FromResult<IRootClaimLease>(_lease);
    }
    public ValueTask CompleteInitializationAsync(IRootClaimLease lease, CancellationToken cancellationToken)
    {
        Assert.Same(_lease, lease);
        using (var exclusive = new FileStream(DatabasePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        { Events.Add("db-closed"); }
        Events.Add("complete");
        if (FailComplete && !PublishBeforeCompleteFailure) throw CompleteFailure;
        WriteJournal("ready");
        if (FailComplete) throw CompleteFailure;
        return ValueTask.CompletedTask;
    }
    private void WriteJournal(string state)
    {
        RootClaimLeaseReference reference = _lease!.Reference;
        File.WriteAllText(Path.Combine(Root, "space.initialization"), string.Join('\n',
            "tracefold-space-initialization:1", state, Context!.SpaceId.ToString(),
            reference.RootIdentity.VolumeSerialNumber.ToString("X16"), reference.RootIdentity.FileId,
            Context.DescriptorSha256, reference.ClaimId.ToString("D"), reference.ProcessEpoch.ToString("D"), ""));
    }
    public RootIdentityProbeResult Probe(string path)
    {
        ProbeCalls++;
        if (UnknownDatabaseIdentity && StringComparer.OrdinalIgnoreCase.Equals(path, Path.Combine(Root, "database")))
            return new(RootIdentityProbeState.Unknown, new IOException("fixture.unknown_database_identity"));
        if (!_identities.TryGetValue(path, out RootIdentitySnapshot? snapshot))
            return new(RootIdentityProbeState.Unknown, new IOException("fixture.unknown_identity"));
        LiveHandles++;
        return new(new Handle(this, snapshot));
    }
    private static RootIdentity Identity(int value) => new(1, value.ToString("X32"));
    private sealed class Handle(BlankSpaceFixture owner, RootIdentitySnapshot snapshot) : IRootIdentityHandle
    { public RootIdentitySnapshot Snapshot => snapshot; public void Dispose() => owner.LiveHandles--; }
    private sealed class Lease(BlankSpaceFixture owner, SpaceContext context) : IRootClaimLease
    {
        public SpaceContext Context => context;
        public RootClaimLeaseReference Reference { get; } = new(Guid.NewGuid(), Guid.NewGuid(), context.SpaceId, context.DataRoot.Identity);
        public void Dispose() { owner.Events.Add("dispose"); if (owner.FailDispose) throw owner.DisposeFailure; }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
    internal static string NewOwnedParent()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, ".git"))
            && !Directory.Exists(Path.Combine(current.FullName, ".git"))) current = current.Parent;
        string workspace = current?.FullName ?? throw new InvalidOperationException("test.tracefold_workspace_required");
        if (!Directory.Exists(Path.Combine(workspace, "apps", "media-desktop", "src")))
            throw new InvalidOperationException("test.tracefold_source_workspace_required");
        return Directory.CreateDirectory(Path.Combine(workspace, "artifacts", "evidence",
            "managed-space-creation-fixtures", Guid.NewGuid().ToString("N"))).FullName;
    }
}
