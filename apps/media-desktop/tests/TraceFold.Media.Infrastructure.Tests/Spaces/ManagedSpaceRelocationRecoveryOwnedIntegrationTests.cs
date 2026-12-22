using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Processes;
using TraceFold.Media.Infrastructure.Spaces;
using TraceFold.Media.Infrastructure.Tests.Comics;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

// Definitions only. This is the protocol stage, not the App/WinUI Host stage.
// A granted native lease does not stand in for Host readiness/business writes.
[Collection("OwnedRelocationRecoverySerial")]
[Trait("Effects", "OwnedSidWin32JsonSqliteProcessJob_NoHost_NoGui")]
public sealed class ManagedSpaceRelocationRecoveryOwnedIntegrationTests
{
    [Fact]
    public Task Fresh_process_recovers_real_new_checkpoint_and_target_lease_while_host_activation_remains_pending()
        => RunOwned(async fixture =>
    {
        OwnedRecoveryChild forward = await fixture.StartAsync("forward", null, TestContext.Current.CancellationToken);
        RecoveryProtocolReceipt prepared = await forward.ReadyAsync(TestContext.Current.CancellationToken);
        Assert.Equal("OwnershipTransferred", fixture.Journal().Checkpoint.ToString());
        Assert.Null(fixture.Journal().CurrentOwnerWriterReference);
        string rawBeforeExit = fixture.RegistryHash();
        await forward.StopAsync("exit-without-finalizing");
        Assert.Equal(rawBeforeExit, fixture.RegistryHash());

        OwnedRecoveryChild recovery = await fixture.StartAsync("recover-writer", null, TestContext.Current.CancellationToken);
        RecoveryProtocolReceipt current = await recovery.ReadyAsync(TestContext.Current.CancellationToken);
        Assert.NotEqual((forward.ProcessId, forward.BirthUtc), (recovery.ProcessId, recovery.BirthUtc));
        Assert.True(current.DatabaseValidated);
        Assert.True(current.WriterIssued);
        Assert.NotEqual(Guid.Empty, current.RecoveryEpoch);
        Assert.NotEqual(prepared.MaintenanceEpoch, current.RecoveryEpoch);
        Assert.Equal(prepared.TargetFileId, current.WriterRootFileId);
        Assert.Equal(prepared.SpaceId, current.SpaceId);
        Assert.Equal(current.RecoveryEpoch, fixture.Journal().Recovery!.Epoch);
        Assert.True(fixture.Journal().Recovery!.IoActive);
        Assert.False(current.HostActivated);
        Assert.False(current.CompleteCalled);

        await recovery.StopAsync("close-never-started-host-and-release");
        ManagedRelocationJournal after = fixture.Journal();
        Assert.True(after.Recovery!.Released);
        Assert.False(after.Recovery.IoActive);
        Assert.True(after.CurrentOwnerHostClosed);
        Assert.False(after.FenceReleased); // The required real App/Host phase has not happened.
        Assert.Empty(fixture.Registry().Registry.WriterSessions);
        Assert.Equal(prepared.SourceDatabaseSha256, fixture.Hash(fixture.SourceDatabase));
        Assert.True(Directory.Exists(fixture.Source));
        Assert.True(Directory.Exists(fixture.Target));
    });

    [Fact]
    public Task Original_forward_lease_still_held_denies_recovery_before_writer_issuance()
        => RunOwned(async fixture =>
    {
        OwnedRecoveryChild forward = await fixture.StartAsync("forward", null, TestContext.Current.CancellationToken);
        await forward.ReadyAsync(TestContext.Current.CancellationToken);
        string before = fixture.RegistryHash();
        OwnedRecoveryChild rejected = await fixture.StartAsync("deny", "live_forward", TestContext.Current.CancellationToken);
        RecoveryProtocolReceipt receipt = await rejected.ReadyAsync(TestContext.Current.CancellationToken);
        Assert.False(receipt.WriterIssued);
        Assert.Equal(ManagedSpaceRecoveryErrorCode.LiveForeignWriter, receipt.FailureCode);
        await rejected.StopAsync("exit");
        Assert.Equal(before, fixture.RegistryHash());
        await forward.StopAsync("exit-without-finalizing");
    });

    [Fact]
    public Task Second_receiver_cannot_sign_a_second_writer_while_the_first_real_receiver_is_held()
        => RunOwned(async fixture =>
    {
        OwnedRecoveryChild forward = await fixture.StartAsync("forward", null, TestContext.Current.CancellationToken);
        await forward.ReadyAsync(TestContext.Current.CancellationToken);
        await forward.StopAsync("exit-without-finalizing");
        OwnedRecoveryChild first = await fixture.StartAsync("recover-writer", null, TestContext.Current.CancellationToken);
        RecoveryProtocolReceipt actual = await first.ReadyAsync(TestContext.Current.CancellationToken);
        string before = fixture.RegistryHash();
        OwnedRecoveryChild second = await fixture.StartAsync("deny", "second_receiver", TestContext.Current.CancellationToken);
        RecoveryProtocolReceipt rejected = await second.ReadyAsync(TestContext.Current.CancellationToken);
        Assert.False(rejected.WriterIssued);
        Assert.Equal(ManagedSpaceRecoveryErrorCode.IoUnknown, rejected.FailureCode);
        await second.StopAsync("exit");
        Assert.Equal(before, fixture.RegistryHash());
        Assert.Equal(actual.WriterLeaseId, fixture.Journal().CurrentOwnerWriterReference!.LeaseId);
        Assert.Single(fixture.Registry().Registry.WriterSessions);
        await first.StopAsync("close-never-started-host-and-release");
    });

    [Theory]
    [InlineData("stale_selector")]
    [InlineData("target_identity")]
    [InlineData("target_database")]
    [InlineData("ownership_missing")]
    [InlineData("ownership_unknown")]
    public Task Changed_checkpoint_evidence_is_rejected_before_any_current_owner_writer(string scenario)
        => RunOwned(async fixture =>
    {
        OwnedRecoveryChild forward = await fixture.StartAsync("forward", null, TestContext.Current.CancellationToken);
        RecoveryProtocolReceipt baseline = await forward.ReadyAsync(TestContext.Current.CancellationToken);
        await forward.StopAsync("exit-without-finalizing");
        fixture.MutateOwnedCheckpoint(scenario);
        OwnedRecoveryChild recovery = await fixture.StartAsync("deny", scenario, TestContext.Current.CancellationToken);
        RecoveryProtocolReceipt receipt = await recovery.ReadyAsync(TestContext.Current.CancellationToken);
        Assert.False(receipt.WriterIssued);
        if (scenario == "stale_selector") Assert.Equal(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, receipt.FailureCode);
        else if (scenario == "target_identity") Assert.Equal(ManagedSpaceRecoveryErrorCode.IdentityMismatch, receipt.FailureCode);
        else if (scenario == "target_database") Assert.Equal(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, receipt.FailureCode);
        else Assert.Equal(typeof(InvalidDataException).FullName, receipt.FailureType);
        await recovery.StopAsync("exit");
        Assert.Equal(baseline.SourceDatabaseSha256, fixture.Hash(fixture.SourceDatabase));
        using JsonDocument raw = JsonDocument.Parse(File.ReadAllBytes(fixture.RegistryPath));
        Assert.Equal(0, raw.RootElement.GetProperty("writerSessions").GetArrayLength());
        Assert.False(receipt.HostActivated);
        Assert.False(receipt.CompleteCalled);
    });

    [Fact]
    public Task Process_exit_with_unconfirmed_recovery_io_does_not_turn_available_files_into_permission()
        => RunOwned(async fixture =>
    {
        OwnedRecoveryChild forward = await fixture.StartAsync("forward", null, TestContext.Current.CancellationToken);
        await forward.ReadyAsync(TestContext.Current.CancellationToken);
        await forward.StopAsync("exit-without-finalizing");
        OwnedRecoveryChild first = await fixture.StartAsync("recover-admission", null, TestContext.Current.CancellationToken);
        RecoveryProtocolReceipt admitted = await first.ReadyAsync(TestContext.Current.CancellationToken);
        Assert.True(admitted.DatabaseValidated);
        Assert.False(admitted.WriterIssued);
        await first.StopAsync("exit-without-release");
        ManagedRelocationJournal pending = fixture.Journal();
        Assert.True(pending.Recovery!.IoActive);
        Assert.Null(pending.CurrentOwnerWriterReference);
        // These exact original files really are openable after that exact child
        // exited. They are NOT used to grant or erase its durable I/O state.
        foreach (string file in new[] { "claim-" + pending.SourceWriter.Reference.LeaseId.ToString("N") + ".lease",
            "maintenance-" + pending.MaintenanceLeaseId.ToString("N") + ".lease" })
        {
            using var observed = new FileStream(Path.Combine(fixture.Namespace, file), FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.True(observed.Length > 0);
        }
        string before = fixture.RegistryHash();
        OwnedRecoveryChild second = await fixture.StartAsync("deny", "unconfirmed_io", TestContext.Current.CancellationToken);
        RecoveryProtocolReceipt rejected = await second.ReadyAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ManagedSpaceRecoveryErrorCode.IoUnknown, rejected.FailureCode);
        Assert.False(rejected.WriterIssued);
        await second.StopAsync("exit");
        Assert.Equal(before, fixture.RegistryHash());
        Assert.True(fixture.Journal().Recovery!.IoActive);
    });

    private static async Task RunOwned(Func<RecoveryOwnedFixture, Task> body)
    {
        RecoveryOwnedFixture fixture = RecoveryOwnedFixture.Create();
        Exception? primary = null;
        try { await body(fixture); } catch (Exception error) { primary = error; }
        var cleanup = new List<Exception>();
        try { await fixture.DisposeAsync(); } catch (Exception error) { cleanup.Add(error); }
        if (cleanup.Count != 0) throw new SpacesFailureAggregateException(new(primary, cleanup,
            SpacesFailurePhase.Unknown, "test.owned_recovery_cleanup_failed"));
        if (primary is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(primary).Throw();
    }
}

[CollectionDefinition("OwnedRelocationRecoverySerial", DisableParallelization = true)]
public sealed class OwnedRelocationRecoverySerialCollection { }

internal sealed record RecoveryProtocolReceipt
{
    public RecoveryProtocolReceipt() { }
    public Guid MigrationId { get; init; }
    public Guid MaintenanceEpoch { get; init; }
    public Guid RecoveryEpoch { get; init; }
    public string SpaceId { get; init; } = "";
    public string TargetFileId { get; init; } = "";
    public string SourceDatabaseSha256 { get; init; } = "";
    public string RegistryRawSha256 { get; init; } = "";
    public bool DatabaseValidated { get; init; }
    public bool WriterIssued { get; init; }
    public Guid? WriterLeaseId { get; init; }
    public string? WriterRootFileId { get; init; }
    public string? FailureCode { get; init; }
    public string? FailureType { get; init; }
    public bool HostActivated { get; init; }
    public bool CompleteCalled { get; init; }
}

// This fixture deliberately reuses ComicFixtures.WorkspaceRoot, the existing
// owned marker/physical guard factory, strict registry codecs and OwnedProcessJob.
// It never deletes a root or changes an ACL. Every invocation gets a fresh leaf.
internal sealed class RecoveryOwnedFixture : IAsyncDisposable
{
    internal const string MarkerVariable = "TRACEFOLD_RECOVERY_OWNED_MARKER";
    internal const string StageVariable = "TRACEFOLD_RECOVERY_OWNED_STAGE";
    internal const string ModeVariable = "TRACEFOLD_RECOVERY_OWNED_MODE";
    internal const string ScenarioVariable = "TRACEFOLD_RECOVERY_OWNED_SCENARIO";
    private readonly string _marker;
    private readonly string _token;
    private readonly List<OwnedRecoveryChild> _children = [];
    private readonly List<IRootIdentityHandle> _guards;
    private RecoveryOwnedFixture(string root, string marker, string token, List<IRootIdentityHandle> guards)
    { Root = root; _marker = marker; _token = token; _guards = guards; }
    public string Root { get; }
    public string Namespace => Path.Combine(Root, "spaces");
    public string Source => Path.Combine(Root, "source");
    public string Target => Path.Combine(Root, "target");
    public string RegistryPath => Path.Combine(Namespace, SpaceRegistryFile.RegistryFileName);
    public string SourceDatabase => Path.Combine(Source, SpaceDescriptorContract.DatabaseRelativePath.Replace('/', Path.DirectorySeparatorChar));
    internal ValueTask<OwnedValidationLaunchEnvironment> OpenScopeAsync(CancellationToken token)
        => OwnedValidationSpaceServicesFactory.CreateExplicitAsync(_marker, _token, token);

    public static RecoveryOwnedFixture Create()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("test.windows_native_scope_required");
        string requested = Environment.GetEnvironmentVariable("TRACEFOLD_SPACES_FIXTURE_ROOT")
            ?? throw new InvalidOperationException("test.explicit_owned_fixture_root_required");
        if (!Path.IsPathFullyQualified(requested)) throw new InvalidOperationException("test.absolute_owned_fixture_root_required");
        var resolver = new Win32RootIdentityResolver();
        var guards = new List<IRootIdentityHandle>();
        try
        {
            IRootIdentityHandle workspace = resolver.Resolve(ComicFixtures.WorkspaceRoot()); guards.Add(workspace);
            IRootIdentityHandle cache = resolver.Resolve(Path.Combine(ComicFixtures.WorkspaceRoot(), ".cache", "tmp")); guards.Add(cache);
            IRootIdentityHandle parent = resolver.Resolve(requested); guards.Add(parent);
            if (!cache.Snapshot.AncestryVerified || !cache.Snapshot.AncestorIdentities.Contains(workspace.Snapshot.Identity)
                || !parent.Snapshot.AncestryVerified || !parent.Snapshot.AncestorIdentities.Contains(cache.Snapshot.Identity))
                throw new InvalidOperationException("test.owned_fixture_parent_outside_workspace_cache");
            string root = Path.Combine(parent.Snapshot.CanonicalPath, "relocation-recovery-" + Guid.NewGuid().ToString("N"));
            if (!OwnedSpaceDirectory.TryCreate(root, new List<string>())) throw new IOException("test.fixture_leaf_already_exists");
            IRootIdentityHandle proof = resolver.Resolve(root); guards.Add(proof);
            if (!proof.Snapshot.AncestryVerified || !proof.Snapshot.AncestorIdentities.Contains(parent.Snapshot.Identity))
                throw new InvalidOperationException("test.fixture_physical_root_changed");
            using WindowsIdentity user = WindowsIdentity.GetCurrent();
            string sid = user.User?.Value ?? throw new InvalidOperationException("test.sid_required");
            string token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var marker = new OwnedValidationMarker(Guid.NewGuid(), "spaces", proof.Snapshot.CanonicalPath, proof.Snapshot.Identity,
                sid, OwnedValidationLaunchMode.Legacy, null);
            string encoded = OwnedValidationMarkerCodec.EncodeForOwnedFixture(marker, token);
            WriteNew(Path.Combine(root, "fixture-marker.json"), JsonSerializer.SerializeToUtf8Bytes(new
                { schema = "tracefold-owned-recovery-protocol", schemaVersion = 1, encodedMarker = encoded,
                    retention = "retain-success-and-failure", hostStage = "NotRun_RequiresActualAppHook", aclMutation = false }));
            return new(proof.Snapshot.CanonicalPath, encoded, token, guards);
        }
        catch (Exception primary)
        {
            var cleanup = new List<Exception>();
            foreach (IRootIdentityHandle guard in guards.AsEnumerable().Reverse())
                try { guard.Dispose(); } catch (Exception error) { cleanup.Add(error); }
            if (cleanup.Count != 0) throw new SpacesFailureAggregateException(new(primary, cleanup,
                SpacesFailurePhase.Unknown, "test.fixture_creation_cleanup_failed"));
            throw;
        }
    }

    public async Task<OwnedRecoveryChild> StartAsync(string mode, string? scenario, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string stage = Path.Combine(Root, "process-" + Guid.NewGuid().ToString("N"));
        if (!OwnedSpaceDirectory.TryCreate(stage, new List<string>())) throw new IOException("test.stage_already_exists");
        string temp = Path.Combine(stage, "tmp");
        if (!OwnedSpaceDirectory.TryCreate(temp, new List<string>())) throw new IOException("test.stage_temp_already_exists");
        string executable = Path.ChangeExtension(typeof(ManagedSpaceRelocationRecoveryProcessHelper).Assembly.Location, ".exe");
        if (!File.Exists(executable)) throw new FileNotFoundException("test.compiled_xunit_apphost_required");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = stage, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in new[] { "-noLogo", "-noAutoReporters", "-parallel", "none", "-explicit", "on", "-method",
            typeof(ManagedSpaceRelocationRecoveryProcessHelper).FullName + ".Run_exact_owned_stage", "-xml", Path.Combine(stage, "child.xml") })
            start.ArgumentList.Add(argument);
        start.Environment["DOTNET_GENERATE_ASPNET_CERTIFICATE"] = "false";
        start.Environment["DOTNET_ADD_GLOBAL_TOOLS_TO_PATH"] = "false";
        start.Environment["TEMP"] = temp; start.Environment["TMP"] = temp;
        start.Environment[MarkerVariable] = _marker;
        start.Environment[OwnedValidationMarkerCodec.TokenEnvironmentVariable] = _token;
        start.Environment[StageVariable] = stage; start.Environment[ModeVariable] = mode;
        start.Environment[ScenarioVariable] = scenario ?? "";
        var process = new Process { StartInfo = start };
        OwnedProcessJob job = OwnedProcessJob.CreateForCurrentPlatform() ?? throw new PlatformNotSupportedException("test.owned_job_required");
        var child = new OwnedRecoveryChild(process, job, stage);
        _children.Add(child); // Preserve the exact owned object even if Start/Assign fails.
        child.StartAndAssign();
        await process.StandardInput.WriteLineAsync("begin".AsMemory(), token).ConfigureAwait(false);
        await process.StandardInput.FlushAsync(token).ConfigureAwait(false);
        return child;
    }

    public SpaceRegistryV3Document Registry() => SpaceRegistryV3Codec.Deserialize(File.ReadAllBytes(RegistryPath));
    public ManagedRelocationJournal Journal() => Registry().ActiveRelocation ?? throw new InvalidDataException("test.active_journal_required");
    public string RegistryHash() => Hash(RegistryPath);
    public string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    public void MutateOwnedCheckpoint(string scenario)
    {
        byte[] before = File.ReadAllBytes(RegistryPath);
        WriteNew(Path.Combine(Root, "negative-registry-before.raw.json"), before);
        if (scenario == "stale_selector")
        {
            SpaceRegistryV3Document current = Registry();
            WriteOperationalRegistry(SpaceRegistryV3Codec.Serialize(new(current.Registry.WithWriterSessions(current.Registry.WriterSessions),
                current.Relocations, current.RetiredRoots)));
        }
        else if (scenario is "ownership_missing" or "ownership_unknown")
        {
            JsonObject raw = JsonNode.Parse(before)!.AsObject();
            if (scenario == "ownership_missing") raw["ownerships"] = new JsonArray();
            else raw["ownerships"]![0]!["fileId"] = "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF";
            WriteOperationalRegistry(JsonSerializer.SerializeToUtf8Bytes(raw));
        }
        else if (scenario == "target_database")
        {
            VerifyOwnedDirectory(Target);
            string database = Path.Combine(Target, SpaceDescriptorContract.DatabaseRelativePath.Replace('/', Path.DirectorySeparatorChar));
            using var output = new FileStream(database, FileMode.Append, FileAccess.Write, FileShare.None);
            output.WriteByte(0x42); output.Flush(flushToDisk: true);
        }
        else if (scenario == "target_identity")
        {
            VerifyOwnedDirectory(Target);
            string retained = Path.Combine(Root, "retained-original-target");
            // Both final absolute paths are checked inside this exact fixture.
            if (!Path.GetFullPath(Target).StartsWith(Path.TrimEndingDirectorySeparator(Root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || !Path.GetFullPath(retained).StartsWith(Path.TrimEndingDirectorySeparator(Root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("test.owned_move_boundary_required");
            Directory.Move(Target, retained);
            if (!OwnedSpaceDirectory.TryCreate(Target, new List<string>())) throw new IOException("test.replacement_leaf_already_exists");
            WriteNew(Path.Combine(Target, SpaceDescriptorContract.RelativeFileName), File.ReadAllBytes(Path.Combine(retained, SpaceDescriptorContract.RelativeFileName)));
        }
        else throw new ArgumentException("test.unknown_negative_scenario");
    }
    private void VerifyOwnedDirectory(string path)
    {
        var resolver = new Win32RootIdentityResolver();
        using IRootIdentityHandle root = resolver.Resolve(Root);
        using IRootIdentityHandle child = resolver.Resolve(path);
        if (!child.Snapshot.AncestryVerified || !child.Snapshot.AncestorIdentities.Contains(root.Snapshot.Identity))
            throw new InvalidOperationException("test.mutation_outside_owned_case");
    }
    private void WriteOperationalRegistry(byte[] bytes)
    { using var output = new FileStream(RegistryPath, FileMode.Open, FileAccess.Write, FileShare.None); output.SetLength(0); output.Write(bytes); output.Flush(true); }
    internal static void WriteNew(string path, byte[] bytes)
    { using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None); output.Write(bytes); output.Flush(true); }

    public async ValueTask DisposeAsync()
    {
        var errors = new List<Exception>();
        foreach (OwnedRecoveryChild child in _children.AsEnumerable().Reverse())
            try { await child.DisposeAsync().ConfigureAwait(false); } catch (Exception error) { errors.Add(error); }
        foreach (IRootIdentityHandle guard in _guards.AsEnumerable().Reverse())
            try { guard.Dispose(); } catch (Exception error) { errors.Add(error); }
        if (errors.Count != 0) throw new AggregateException("test.owned_helper_close_unconfirmed", errors);
        // No deletion, ACL edits, production namespace, or rollback of failed fixtures.
    }
}

internal sealed class OwnedRecoveryChild(Process process, OwnedProcessJob job, string stage) : IAsyncDisposable
{
    private readonly CancellationTokenSource _capture = new();
    private readonly object _closeSync = new();
    private Task? _closeTask;
    private Task<string>? _stdout;
    private Task<string>? _stderr;
    private bool _started;
    private bool _stdoutAttempted, _stderrAttempted, _exitAttempted;
    private bool _stdoutCaptured, _stderrCaptured;
    private bool _jobCloseAttempted, _processCloseAttempted, _captureCloseAttempted;
    private bool _jobClosed, _processClosed, _captureClosed;
    public int ProcessId { get; private set; }
    public DateTime BirthUtc { get; private set; }
    public void StartAndAssign()
    {
        _started = process.Start();
        if (!_started) throw new InvalidOperationException("test.helper_start_failed");
        ProcessId = process.Id;
        BirthUtc = process.StartTime.ToUniversalTime();
        _stdout = process.StandardOutput.ReadToEndAsync(_capture.Token); _stderr = process.StandardError.ReadToEndAsync(_capture.Token);
        job.Assign(process); // Helper waits on stdin before any namespace/native/SQLite work.
    }
    public async Task<RecoveryProtocolReceipt> ReadyAsync(CancellationToken token)
    {
        string path = Path.Combine(stage, "ready.json");
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(90);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return JsonSerializer.Deserialize<RecoveryProtocolReceipt>(stream)
                    ?? throw new InvalidDataException("test.helper_receipt_required");
            }
            catch (FileNotFoundException) { }
            if (process.HasExited) throw new InvalidOperationException("test.helper_exited_before_receipt");
            if (DateTimeOffset.UtcNow >= deadline) throw new TimeoutException("test.helper_ready_not_observed");
            await Task.Delay(25, token).ConfigureAwait(false);
        }
    }
    public async Task StopAsync(string command)
    {
        Task? existing;
        lock (_closeSync) existing = _closeTask;
        if (existing is not null) { await existing.ConfigureAwait(false); return; }
        if (_started && !process.HasExited)
        {
            process.StandardInput.WriteLine(command); process.StandardInput.Flush();
            // Cleanup has its own bound and must still join when the test token is cancelled.
            using var close = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await process.WaitForExitAsync(close.Token).ConfigureAwait(false);
        }
        if (_started && process.ExitCode != 0) throw new InvalidOperationException("test.helper_nonzero_exit");
        await CloseAsync().ConfigureAwait(false);
    }
    private Task CloseAsync()
    {
        // The cached task includes failure. Never replay CreateNew or a partial
        // write after one evidence item succeeded and a later item failed.
        lock (_closeSync) return _closeTask ??= CloseCoreAsync();
    }
    private async Task CloseCoreAsync()
    {
        Exception? primary = null;
        var cleanup = new List<Exception>();
        bool exited = !_started;
        int? exitCode = null;
        try
        {
            if (_started)
            {
                try { exited = process.HasExited; }
                catch (Exception error) { Failed(error); }
                if (!exited)
                {
                    // Existing exact-owned Job is the only termination backstop.
                    // Its close result never substitutes for observed process exit.
                    CloseJob();
                    try
                    {
                        using var close = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                        await process.WaitForExitAsync(close.Token).ConfigureAwait(false);
                        exited = true;
                    }
                    catch (Exception error) { Failed(error); }
                }
                if (exited)
                    try { exitCode = process.ExitCode; } catch (Exception error) { Failed(error); }
            }
            if (!exited)
            {
                // Do not wait indefinitely on redirected pipes when exit could
                // not be observed. Capture cancellation is a failure, not empty
                // successful output or proof that the owned child has stopped.
                try { _capture.Cancel(); } catch (Exception error) { Failed(error); }
            }
            if (_stdout is not null && !_stdoutAttempted)
            {
                _stdoutAttempted = true;
                try
                {
                    string output = await _stdout.ConfigureAwait(false);
                    RecoveryOwnedFixture.WriteNew(Path.Combine(stage, "stdout.log"), System.Text.Encoding.UTF8.GetBytes(output));
                    _stdoutCaptured = true;
                }
                catch (Exception error) { Failed(error); }
            }
            if (_stderr is not null && !_stderrAttempted)
            {
                _stderrAttempted = true;
                try
                {
                    string output = await _stderr.ConfigureAwait(false);
                    RecoveryOwnedFixture.WriteNew(Path.Combine(stage, "stderr.log"), System.Text.Encoding.UTF8.GetBytes(output));
                    _stderrCaptured = true;
                }
                catch (Exception error) { Failed(error); }
            }
        }
        finally
        {
            // Independent attempts: a failed evidence write or one Dispose must
            // not skip either of the other exact owned resource closes.
            CloseJob();
            if (!_processCloseAttempted)
            {
                _processCloseAttempted = true;
                try { process.Dispose(); _processClosed = true; } catch (Exception error) { Failed(error); }
            }
            if (!_captureCloseAttempted)
            {
                _captureCloseAttempted = true;
                try { _capture.Dispose(); _captureClosed = true; } catch (Exception error) { Failed(error); }
            }
            if (_started && !_exitAttempted)
            {
                _exitAttempted = true;
                try
                {
                    RecoveryOwnedFixture.WriteNew(Path.Combine(stage, "exit.json"), JsonSerializer.SerializeToUtf8Bytes(new
                    { processId = ProcessId, birthUtc = BirthUtc, exitCode, exited,
                        stdoutAttempted = _stdoutAttempted, stdoutCaptured = _stdoutCaptured,
                        stderrAttempted = _stderrAttempted, stderrCaptured = _stderrCaptured,
                        jobCloseAttempted = _jobCloseAttempted, jobClosed = _jobClosed,
                        processCloseAttempted = _processCloseAttempted, processClosed = _processClosed,
                        captureCloseAttempted = _captureCloseAttempted, captureClosed = _captureClosed }));
                }
                catch (Exception error) { Failed(error); }
            }
        }
        ThrowFailures(primary, cleanup);

        void Failed(Exception error)
        { if (primary is null) primary = error; else if (!ReferenceEquals(primary, error)) cleanup.Add(error); }
        void CloseJob()
        {
            if (_jobCloseAttempted) return;
            _jobCloseAttempted = true;
            try { job.Dispose(); _jobClosed = true; } catch (Exception error) { Failed(error); }
        }
    }
    public async ValueTask DisposeAsync()
    {
        Exception? primary = null;
        try { await StopAsync("exit").ConfigureAwait(false); return; }
        catch (Exception error) { primary = error; }
        var cleanup = new List<Exception>();
        try { await CloseAsync().ConfigureAwait(false); }
        catch (Exception error) { if (!ReferenceEquals(primary, error)) cleanup.Add(error); }
        ThrowFailures(primary, cleanup);
    }
    private static void ThrowFailures(Exception? primary, List<Exception> cleanup)
    {
        if (cleanup.Count != 0) throw new SpacesFailureAggregateException(new(primary, cleanup,
            SpacesFailurePhase.Unknown, "test.owned_child_close_failed"));
        if (primary is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(primary).Throw();
    }
}
