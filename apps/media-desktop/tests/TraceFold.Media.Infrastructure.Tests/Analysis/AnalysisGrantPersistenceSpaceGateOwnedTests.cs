using System.Runtime.ExceptionServices;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.LibraryLifecycle;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Persistence.Analysis;
using TraceFold.Media.Infrastructure.Settings;
using TraceFold.Media.Infrastructure.Spaces;
using TraceFold.Media.Infrastructure.Tests.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Analysis;

/// <summary>
/// Explicit owned native/JSON/SQLite definitions. Each case creates one fresh
/// retained fixture leaf and never deletes successful or failed evidence.
/// </summary>
[Collection("OwnedRelocationRecoverySerial")]
[Trait(
    "Effects",
    "OwnedSidWin32JsonSqlite_NoProcess_NoHost_NoDelete")]
public sealed class AnalysisGrantPersistenceSpaceGateOwnedTests
{
    private static readonly TimeSpan CleanupTimeout =
        TimeSpan.FromSeconds(30);
    private static readonly object CleanupEvidenceSync = new();
    private static readonly List<object> RetainedCleanupEvidence = [];

    [Fact]
    public async Task Exact_binding_opens_real_fixed_sqlite_and_closes_context_use_before_grant_and_parent()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        OwnedGateEnvironment environment =
            await OwnedGateEnvironment.CreateAsync(token);
        AnalysisGrantPersistenceSpaceGate? gate = null;
        IAnalysisGrantPersistenceSpaceUse? spaceUse = null;
        IAnalysisGrantPersistenceSpaceUse? acquiredUse = null;
        IAnalysisGrantPersistenceContextUse? contextUse = null;
        Task? contextCloseTask = null;
        Task? spaceCloseTask = null;
        Task? environmentCloseTask = null;
        Exception? primary = null;
        var cleanupFailures = new List<Exception>();
        bool acquireUnresolved = false;
        bool contextClosed = true;
        bool spaceClosed = true;
        bool environmentClosed = false;
        try
        {
            gate = new AnalysisGrantPersistenceSpaceGate(
                environment.Factory,
                environment.ManagedParent,
                environment.Contexts);
            acquireUnresolved = true;
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse> acquired =
                await gate.AcquireAsync(
                    environment.SpaceId,
                    token);
            acquiredUse = acquired.Value;
            if (acquired.Status
                    == AnalysisGrantPersistenceGateStatus.Verified
                && acquiredUse is not null)
            {
                spaceUse = acquiredUse;
                spaceClosed = false;
                acquireUnresolved = false;
            }
            else if (acquired.Status
                    == AnalysisGrantPersistenceGateStatus.Unauthorized
                && acquiredUse is null)
            {
                acquireUnresolved = false;
            }

            Assert.Equal(
                AnalysisGrantPersistenceGateStatus.Verified,
                acquired.Status);
            Assert.NotNull(acquiredUse);
            if (spaceUse is null)
            {
                throw new InvalidOperationException(
                    "test.gate_verified_use_missing");
            }
            Assert.Same(environment.ManagedParent, spaceUse.ManagedLease);
            Assert.Equal(environment.SpaceId, spaceUse.Context.SpaceId);
            Assert.Equal(
                Path.GetFullPath(environment.DatabasePath),
                Path.GetFullPath(Path.Combine(
                    spaceUse.Context.DataRoot.CanonicalPath,
                    SpaceDescriptorContract.DatabaseRelativePath)));

            contextUse =
                await spaceUse.OpenContextAsync(token);
            contextClosed = false;
            MediaDesktopDbContext context = contextUse.Context;
            SqliteConnection connection = Assert.IsType<
                SqliteConnection>(context.Database.GetDbConnection());
            Assert.Same(connection, context.Database.GetDbConnection());
            var connectionString =
                new SqliteConnectionStringBuilder(
                    connection.ConnectionString);
            Assert.Equal(
                SqliteOpenMode.ReadWrite,
                connectionString.Mode);
            Assert.False(connectionString.Pooling);
            AssertPathEqual(
                environment.DatabasePath,
                connectionString.DataSource);
            AssertPathEqual(
                environment.DatabasePath,
                connection.DataSource);

            using (var pin = new FileStream(
                environment.DatabasePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite))
            {
                Assert.Equal(
                    spaceUse.DatabaseIdentity,
                    Win32RootIdentityResolver
                        .ReadExactRegularFileIdentity(
                            pin,
                            environment.DatabasePath));
            }

            contextCloseTask =
                StartContextClose(contextUse);
            await contextCloseTask.WaitAsync(CleanupTimeout, token);
            contextClosed = true;
            contextUse = null;
            spaceCloseTask =
                StartSpaceClose(spaceUse);
            await spaceCloseTask.WaitAsync(CleanupTimeout, token);
            spaceClosed = true;
            spaceUse = null;
            environmentCloseTask =
                StartEnvironmentClose(environment);
            await environmentCloseTask.WaitAsync(CleanupTimeout, token);
            environmentClosed = true;
        }
        catch (Exception exception)
        {
            primary = exception;
        }
        finally
        {
            if (!contextClosed)
            {
                try
                {
                    contextCloseTask ??=
                        contextUse is null
                        ? Task.FromException(new InvalidOperationException(
                            "test.context_close_task_missing"))
                        : StartContextClose(contextUse);
                    Task contextClose = contextCloseTask!;
                    await AwaitOwnedCleanupAsync(contextClose);
                    contextClosed = true;
                    contextUse = null;
                }
                catch (Exception exception)
                {
                    cleanupFailures.Add(exception);
                    RetainCleanupEvidence(
                        contextUse,
                        contextCloseTask,
                        spaceUse,
                        gate,
                        environment);
                }
            }
            if (contextClosed && !spaceClosed)
            {
                if (spaceUse is null)
                {
                    spaceClosed = true;
                }
                else
                {
                    try
                    {
                        spaceCloseTask ??=
                            StartSpaceClose(spaceUse);
                        Task spaceClose = spaceCloseTask!;
                        await AwaitOwnedCleanupAsync(spaceClose);
                        spaceClosed = true;
                        spaceUse = null;
                    }
                    catch (Exception exception)
                    {
                        cleanupFailures.Add(exception);
                        RetainCleanupEvidence(
                            spaceUse,
                            spaceCloseTask,
                            gate,
                            environment);
                    }
                }
            }
            if (!acquireUnresolved
                && contextClosed
                && spaceClosed
                && !environmentClosed)
            {
                try
                {
                    environmentCloseTask ??=
                        StartEnvironmentClose(environment);
                    Task environmentClose = environmentCloseTask!;
                    await AwaitOwnedCleanupAsync(environmentClose);
                    environmentClosed = true;
                }
                catch (Exception exception)
                {
                    cleanupFailures.Add(exception);
                    RetainCleanupEvidence(
                        environment,
                        environmentCloseTask);
                }
            }
            else if (acquireUnresolved)
            {
                RetainCleanupEvidence(
                    gate,
                    acquiredUse,
                    environment);
            }
        }
        ThrowCollectedFailures(primary, cleanupFailures);
        Assert.True(environmentClosed);
        Assert.True(Directory.Exists(environment.RootPath));
    }

    [Fact]
    public async Task Same_path_but_different_context_factory_instance_is_denied_without_opening()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        OwnedGateEnvironment environment =
            await OwnedGateEnvironment.CreateAsync(token);
        AnalysisGrantPersistenceSpaceGate? gate = null;
        IAnalysisGrantPersistenceSpaceUse? acquiredUse = null;
        Task? environmentCloseTask = null;
        Exception? primary = null;
        var cleanupFailures = new List<Exception>();
        bool acquireUnresolved = false;
        bool environmentClosed = false;
        try
        {
            var differentContexts =
                new ControlledContexts(environment.DatabasePath);
            int ownerContextCallsBefore =
                environment.Contexts.CallCount;
            gate = new AnalysisGrantPersistenceSpaceGate(
                environment.Factory,
                environment.ManagedParent,
                differentContexts);

            acquireUnresolved = true;
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse> acquired =
                await gate.AcquireAsync(
                    environment.SpaceId,
                    token);
            acquiredUse = acquired.Value;
            if (
                acquired.Status
                    == AnalysisGrantPersistenceGateStatus.Unauthorized
                && acquiredUse is null)
            {
                acquireUnresolved = false;
            }

            Assert.Equal(
                AnalysisGrantPersistenceGateStatus.Unauthorized,
                acquired.Status);
            Assert.Null(acquired.Value);
            Assert.Equal(
                ownerContextCallsBefore,
                environment.Contexts.CallCount);
            Assert.Equal(0, differentContexts.CallCount);
        }
        catch (Exception exception)
        {
            primary = exception;
        }
        finally
        {
            if (!acquireUnresolved)
            {
                try
                {
                    environmentCloseTask ??=
                        StartEnvironmentClose(environment);
                    Task environmentClose = environmentCloseTask!;
                    await AwaitOwnedCleanupAsync(environmentClose);
                    environmentClosed = true;
                }
                catch (Exception exception)
                {
                    cleanupFailures.Add(exception);
                    RetainCleanupEvidence(
                        environment,
                        environmentCloseTask);
                }
            }
            else
            {
                RetainCleanupEvidence(
                    gate,
                    acquiredUse,
                    environment);
            }
        }
        ThrowCollectedFailures(primary, cleanupFailures);
        Assert.True(environmentClosed);
    }

    [Fact]
    public async Task Space_close_waits_for_in_flight_opening_and_cancellation_releases_owned_resources()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        OwnedGateEnvironment? environment = null;
        AnalysisGrantPersistenceSpaceGate? gate = null;
        IAnalysisGrantPersistenceSpaceUse? spaceUse = null;
        IAnalysisGrantPersistenceSpaceUse? acquiredUse = null;
        Task<IAnalysisGrantPersistenceContextUse>? opening = null;
        Task? closing = null;
        Task? contextCloseTask = null;
        Task? environmentCloseTask = null;
        IAnalysisGrantPersistenceContextUse? deliveredContextUse = null;
        Exception? primary = null;
        Exception? openingFailure = null;
        var cleanupFailures = new List<Exception>();
        bool openingTerminalKnown = true;
        bool openingDeliveredContext = false;
        bool acquireUnresolved = false;
        bool spaceUseClosed = false;
        bool factoryClosed = false;
        bool parentClosed = false;
        bool environmentClosed = false;
        using var cancellation =
            CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            environment =
                await OwnedGateEnvironment.CreateAsync(token);
            gate = new AnalysisGrantPersistenceSpaceGate(
                environment.Factory,
                environment.ManagedParent,
                environment.Contexts);
            acquireUnresolved = true;
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse> acquired =
                await gate.AcquireAsync(
                    environment.SpaceId,
                    token);
            acquiredUse = acquired.Value;
            if (acquired.Status
                    == AnalysisGrantPersistenceGateStatus.Verified
                && acquiredUse is not null)
            {
                spaceUse = acquiredUse;
                acquireUnresolved = false;
            }
            else if (acquired.Status
                    == AnalysisGrantPersistenceGateStatus.Unauthorized
                && acquiredUse is null)
            {
                acquireUnresolved = false;
            }
            Assert.Equal(
                AnalysisGrantPersistenceGateStatus.Verified,
                acquired.Status);
            Assert.NotNull(acquiredUse);
            if (spaceUse is null)
            {
                throw new InvalidOperationException(
                    "test.gate_verified_use_missing");
            }

            // Factory.Acquire and its temporary verification/settings contexts
            // have completed. Arm only the next actual Gate context request.
            int contextCallsBeforeGate =
                environment.Contexts.CallCount;
            Assert.True(contextCallsBeforeGate > 0);
            environment.Contexts.ArmNextOpeningBarrier();
            opening = spaceUse
                .OpenContextAsync(cancellation.Token)
                .AsTask();
            openingTerminalKnown = false;
            await environment.Contexts
                .OpeningEntered
                .WaitAsync(CleanupTimeout, token);
            Assert.Equal(
                contextCallsBeforeGate + 1,
                environment.Contexts.CallCount);

            closing = spaceUse.DisposeAsync().AsTask();
            Assert.False(opening.IsCompleted);
            Assert.False(closing.IsCompleted);

            cancellation.Cancel();
        }
        catch (Exception exception)
        {
            primary = exception;
        }
        finally
        {
            try
            {
                cancellation.Cancel();
            }
            catch (Exception exception)
            {
                cleanupFailures.Add(exception);
            }
            try
            {
                environment?.Contexts.ReleaseOpeningBarrier();
            }
            catch (Exception exception)
            {
                cleanupFailures.Add(exception);
            }

            if (opening is not null)
            {
                try
                {
                    deliveredContextUse = await opening
                        .WaitAsync(
                            CleanupTimeout,
                            CancellationToken.None);
                    openingDeliveredContext = true;
                    openingTerminalKnown = true;
                }
                catch (OperationCanceledException exception)
                {
                    openingTerminalKnown =
                        opening.Status == TaskStatus.Canceled;
                    openingFailure = exception;
                }
                catch (TimeoutException exception)
                {
                    openingTerminalKnown = false;
                    openingFailure = exception;
                }
                catch (Exception exception)
                {
                    openingTerminalKnown = true;
                    openingFailure = exception;
                }
            }

            if (opening is not null && !openingTerminalKnown)
            {
                RetainCleanupEvidence(
                    opening,
                    spaceUse,
                    environment,
                    closing);
            }

            bool contextUseClosed =
                opening is null || openingTerminalKnown;
            if (deliveredContextUse is not null)
            {
                try
                {
                    contextCloseTask =
                        StartContextClose(deliveredContextUse);
                    Task contextClose = contextCloseTask!;
                    await AwaitOwnedCleanupAsync(contextClose);
                    deliveredContextUse = null;
                }
                catch (Exception exception)
                {
                    contextUseClosed = false;
                    cleanupFailures.Add(exception);
                    RetainCleanupEvidence(
                        deliveredContextUse,
                        contextCloseTask,
                        spaceUse,
                        environment,
                        opening,
                        closing);
                }
            }

            if (!acquireUnresolved
                && openingTerminalKnown
                && contextUseClosed)
            {
                if (spaceUse is null)
                {
                    spaceUseClosed = true;
                }
                else
                {
                    if (closing is null)
                    {
                        try
                        {
                            closing =
                                StartSpaceClose(spaceUse);
                        }
                        catch (Exception exception)
                        {
                            closing = Task.FromException(exception);
                        }
                    }
                    Task spaceClose = closing!;
                    try
                    {
                        await AwaitOwnedCleanupAsync(spaceClose);
                        spaceUseClosed = true;
                    }
                    catch (Exception exception)
                    {
                        cleanupFailures.Add(exception);
                        RetainCleanupEvidence(
                            spaceUse,
                            environment,
                            opening,
                            closing);
                    }
                }
            }
            else
            {
                if (acquireUnresolved)
                {
                    RetainCleanupEvidence(
                        gate,
                        acquiredUse,
                        environment,
                        opening,
                        closing);
                }
                if (closing is not null)
                {
                    Task observedClose = closing;
                    try
                    {
                        await AwaitOwnedCleanupAsync(observedClose);
                    }
                    catch (Exception exception)
                    {
                        cleanupFailures.Add(exception);
                    }
                }
            }

            if (spaceUseClosed && environment is not null)
            {
                try
                {
                    await environment.DisposeFactoryAsync()
                        .WaitAsync(
                            CleanupTimeout,
                            CancellationToken.None);
                    factoryClosed = true;
                }
                catch (Exception exception)
                {
                    cleanupFailures.Add(exception);
                    RetainCleanupEvidence(environment);
                }
                if (factoryClosed)
                {
                    try
                    {
                        await environment.DisposeParentAsync()
                            .WaitAsync(
                                CleanupTimeout,
                                CancellationToken.None);
                        parentClosed = true;
                    }
                    catch (Exception exception)
                    {
                        cleanupFailures.Add(exception);
                        RetainCleanupEvidence(environment);
                    }
                }
                if (parentClosed)
                {
                    try
                    {
                        environmentCloseTask ??=
                            StartEnvironmentClose(environment);
                        Task environmentClose =
                            environmentCloseTask!;
                        await AwaitOwnedCleanupAsync(environmentClose);
                        environmentClosed = true;
                    }
                    catch (Exception exception)
                    {
                        cleanupFailures.Add(exception);
                        RetainCleanupEvidence(
                            environment,
                            environmentCloseTask);
                    }
                }
            }
        }

        Exception? openingIssue = null;
        if (opening is not null)
        {
            if (!openingTerminalKnown)
            {
                openingIssue = openingFailure
                    ?? new InvalidOperationException(
                        "test.opening_terminal_unknown");
            }
            else if (openingDeliveredContext)
            {
                openingIssue = new InvalidOperationException(
                    "test.opening_returned_context_after_cancellation");
            }
            else if (openingFailure
                is not OperationCanceledException)
            {
                openingIssue = openingFailure
                    ?? new InvalidOperationException(
                        "test.opening_terminal_missing");
            }
        }
        if (openingIssue is not null)
        {
            if (primary is null)
            {
                primary = openingIssue;
            }
            else
            {
                cleanupFailures.Add(openingIssue);
            }
        }
        if (primary is not null)
        {
            if (cleanupFailures.Count != 0)
            {
                primary = new AggregateException(
                    cleanupFailures.Prepend(primary));
            }
            ExceptionDispatchInfo.Capture(primary).Throw();
        }
        if (cleanupFailures.Count != 0)
        {
            var failure = new AggregateException(cleanupFailures);
            failure.Data["ReachableResources"] =
                Array.AsReadOnly(RetainedCleanupEvidence.ToArray());
            throw failure;
        }
        Assert.True(spaceUseClosed);
        Assert.True(factoryClosed);
        Assert.True(parentClosed);
        Assert.True(environmentClosed);
        Assert.True(Directory.Exists(environment!.RootPath));
    }

    private static void RetainCleanupEvidence(
        params object?[] resources)
    {
        lock (CleanupEvidenceSync)
        {
            foreach (object? resource in resources)
            {
                if (resource is not null
                    && !RetainedCleanupEvidence.Any(item =>
                        ReferenceEquals(item, resource)))
                {
                    RetainedCleanupEvidence.Add(resource);
                }
            }
        }
    }

    private static void ThrowCollectedFailures(
        Exception? primary,
        IReadOnlyList<Exception> cleanupFailures)
    {
        if (primary is null && cleanupFailures.Count == 0)
        {
            return;
        }
        if (primary is not null && cleanupFailures.Count == 0)
        {
            ExceptionDispatchInfo.Capture(primary).Throw();
        }

        Exception failure = primary is null
            ? new AggregateException(cleanupFailures)
            : new AggregateException(
                cleanupFailures.Prepend(primary));
        failure.Data["ReachableResources"] =
            Array.AsReadOnly(RetainedCleanupEvidence.ToArray());
        ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static Task AwaitOwnedCleanupAsync(Task task) =>
        task.WaitAsync(CleanupTimeout, CancellationToken.None);

    private static Task StartContextClose(
        IAnalysisGrantPersistenceContextUse contextUse)
    {
        try
        {
            return contextUse.DisposeAsync().AsTask();
        }
        catch (Exception exception)
        {
            return Task.FromException(exception);
        }
    }

    private static Task StartSpaceClose(
        IAnalysisGrantPersistenceSpaceUse spaceUse)
    {
        try
        {
            return spaceUse.DisposeAsync().AsTask();
        }
        catch (Exception exception)
        {
            return Task.FromException(exception);
        }
    }

    private static Task StartEnvironmentClose(
        OwnedGateEnvironment environment)
    {
        try
        {
            return environment.DisposeAsync().AsTask();
        }
        catch (Exception exception)
        {
            return Task.FromException(exception);
        }
    }

    private static void AssertPathEqual(
        string expected,
        string? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(expected)),
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(actual!)),
            ignoreCase: true);
    }

    private sealed class OwnedGateEnvironment : IAsyncDisposable
    {
        private readonly object _closeSync = new();
        private Task? _factoryDisposeTask;
        private Task? _parentDisposeTask;
        private Task? _launchDisposeTask;
        private Task? _fixtureDisposeTask;

        private OwnedGateEnvironment(
            RecoveryOwnedFixture fixture,
            OwnedValidationLaunchEnvironment launch,
            IRootClaimLease managedParent,
            ControlledContexts contexts,
            CurrentHostLibraryLifecycleGrantFactory factory,
            SpaceId spaceId,
            AppDataPaths paths)
        {
            Fixture = fixture;
            Launch = launch;
            ManagedParent = managedParent;
            Contexts = contexts;
            Factory = factory;
            SpaceId = spaceId;
            Paths = paths;
        }

        private RecoveryOwnedFixture Fixture { get; }

        private OwnedValidationLaunchEnvironment Launch { get; }

        internal IRootClaimLease ManagedParent { get; }

        internal ControlledContexts Contexts { get; }

        internal CurrentHostLibraryLifecycleGrantFactory Factory { get; }

        internal SpaceId SpaceId { get; }

        internal AppDataPaths Paths { get; }

        internal string RootPath => Fixture.Root;

        internal string DatabasePath => Paths.DatabasePath;

        internal static async Task<OwnedGateEnvironment>
            CreateAsync(CancellationToken cancellationToken)
        {
            RecoveryOwnedFixture fixture =
                RecoveryOwnedFixture.Create();
            OwnedValidationLaunchEnvironment? launch = null;
            IRootClaimLease? managedParent = null;
            try
            {
                launch =
                    await fixture.OpenScopeAsync(cancellationToken);
                var creator = new ManagedSpaceCreationService(
                    launch.Coordinator,
                    launch.IdentityProbe);
                ManagedSpaceCreationResult created =
                    await creator.CreateAsync(
                        new(
                            "Space gate owned",
                            fixture.Root,
                            "managed",
                            ManagedSpaceNamespaceIntent
                                .BootstrapNewNamespace),
                        cancellationToken);
                Assert.True(created.Ready);
                SpaceContext context =
                    await launch.Coordinator
                        .ResolveRegisteredReadyAsync(
                            created.SpaceId,
                            cancellationToken);
                managedParent =
                    await launch.Coordinator.AcquireAsync(
                        new(
                            context,
                            RootClaimOperation
                                .OpenExistingSpace,
                            RootWriterBoundary
                                .CooperatingManagedWritersOnly,
                            []),
                        cancellationToken);
                var contexts =
                    new ControlledContexts(
                        created.Paths.DatabasePath);
                var factory =
                    new CurrentHostLibraryLifecycleGrantFactory(
                        contexts,
                        created.Paths,
                        new EfDirectorySettingsStore(contexts),
                        launch.Coordinator,
                        new LibraryLifecycleContentUseRegistry(),
                        managedParent);
                return new(
                    fixture,
                    launch,
                    managedParent,
                    contexts,
                    factory,
                    created.SpaceId,
                    created.Paths);
            }
            catch (Exception primary)
            {
                var cleanupFailures = new List<Exception>();
                bool parentClosed = managedParent is null;
                if (managedParent is not null)
                {
                    try
                    {
                        await managedParent.DisposeAsync();
                        parentClosed = true;
                    }
                    catch (Exception exception)
                    {
                        cleanupFailures.Add(exception);
                    }
                }
                bool launchClosed = launch is null;
                if (parentClosed && launch is not null)
                {
                    try
                    {
                        launch.Dispose();
                        launchClosed = true;
                    }
                    catch (Exception exception)
                    {
                        cleanupFailures.Add(exception);
                    }
                }
                if (parentClosed && launchClosed)
                {
                    try
                    {
                        await fixture.DisposeAsync();
                    }
                    catch (Exception exception)
                    {
                        cleanupFailures.Add(exception);
                    }
                }
                if (cleanupFailures.Count != 0)
                {
                    throw CleanupUnknown(
                        new AggregateException(
                            cleanupFailures.Prepend(primary)),
                        managedParent,
                        launch,
                        fixture);
                }
                throw;
            }
        }

        internal Task DisposeFactoryAsync()
        {
            lock (_closeSync)
            {
                if (_factoryDisposeTask is not null)
                {
                    return _factoryDisposeTask;
                }
                try
                {
                    return _factoryDisposeTask =
                        Factory.DisposeAsync().AsTask();
                }
                catch (Exception exception)
                {
                    return _factoryDisposeTask =
                        Task.FromException(exception);
                }
            }
        }

        internal Task DisposeParentAsync()
        {
            lock (_closeSync)
            {
                if (_parentDisposeTask is not null)
                {
                    return _parentDisposeTask;
                }
                try
                {
                    return _parentDisposeTask =
                        ManagedParent.DisposeAsync().AsTask();
                }
                catch (Exception exception)
                {
                    return _parentDisposeTask =
                        Task.FromException(exception);
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await DisposeFactoryAsync();
            }
            catch (Exception exception)
            {
                throw CleanupUnknown(
                    exception,
                    Factory,
                    ManagedParent,
                    Launch,
                    Fixture);
            }
            try
            {
                await DisposeParentAsync();
            }
            catch (Exception exception)
            {
                throw CleanupUnknown(
                    exception,
                    ManagedParent,
                    Launch,
                    Fixture);
            }
            try
            {
                await DisposeLaunchAsync();
            }
            catch (Exception exception)
            {
                throw CleanupUnknown(
                    exception,
                    Launch,
                    Fixture);
            }
            try
            {
                await DisposeFixtureAsync();
            }
            catch (Exception exception)
            {
                throw CleanupUnknown(exception, Fixture);
            }
        }

        private Task DisposeLaunchAsync()
        {
            lock (_closeSync)
            {
                if (_launchDisposeTask is not null)
                {
                    return _launchDisposeTask;
                }
                try
                {
                    Launch.Dispose();
                    return _launchDisposeTask =
                        Task.CompletedTask;
                }
                catch (Exception exception)
                {
                    return _launchDisposeTask =
                        Task.FromException(exception);
                }
            }
        }

        private Task DisposeFixtureAsync()
        {
            lock (_closeSync)
            {
                if (_fixtureDisposeTask is not null)
                {
                    return _fixtureDisposeTask;
                }
                try
                {
                    return _fixtureDisposeTask =
                        Fixture.DisposeAsync().AsTask();
                }
                catch (Exception exception)
                {
                    return _fixtureDisposeTask =
                        Task.FromException(exception);
                }
            }
        }

        private static InvalidOperationException CleanupUnknown(
            Exception failure,
            params object?[] reachableResources)
        {
            var result = new InvalidOperationException(
                "test.owned_gate_cleanup_unknown",
                failure);
            result.Data["ReachableResources"] =
                Array.AsReadOnly(
                    reachableResources
                        .Where(resource => resource is not null)
                        .Cast<object>()
                        .ToArray());
            return result;
        }
    }

    private sealed class ControlledContexts(
        string databasePath)
        : IDbContextFactory<MediaDesktopDbContext>
    {
        private readonly DbContextOptions<MediaDesktopDbContext>
            _options =
                new DbContextOptionsBuilder<MediaDesktopDbContext>()
                    .UseSqlite(
                        new SqliteConnectionStringBuilder
                        {
                            DataSource = databasePath,
                            Mode = SqliteOpenMode.ReadWrite,
                            Pooling = false
                        }.ToString())
                    .Options;
        private readonly TaskCompletionSource _openingEntered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource? _releaseOpening;
        private int _armed;
        private int _blocked;
        private int _callCount;

        internal int CallCount => Volatile.Read(ref _callCount);

        internal Task OpeningEntered => _openingEntered.Task;

        internal void ArmNextOpeningBarrier()
        {
            _releaseOpening =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
            if (Interlocked.CompareExchange(
                    ref _armed,
                    1,
                    0) != 0)
            {
                throw new InvalidOperationException(
                    "test.opening_barrier_already_armed");
            }
        }

        internal void ReleaseOpeningBarrier()
        {
            _releaseOpening?.TrySetResult();
        }

        public MediaDesktopDbContext CreateDbContext()
        {
            if (Volatile.Read(ref _armed) != 0)
            {
                throw new InvalidOperationException(
                    "test.synchronous_context_after_barrier");
            }
            return new MediaDesktopDbContext(_options);
        }

        public async Task<MediaDesktopDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _callCount);
            TaskCompletionSource? release = _releaseOpening;
            if (release is not null
                && Interlocked.CompareExchange(
                    ref _blocked,
                    1,
                    0) == 0)
            {
                _openingEntered.TrySetResult();
                await release.Task
                    .WaitAsync(cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new MediaDesktopDbContext(_options);
        }
    }
}
