using System.Security.Cryptography;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Services;

public sealed class CreatedBackupFolderOpenerTests
{
    [Fact]
    public async Task Opens_exact_created_local_folder_without_scanning_or_changing_it()
    {
        Fixture fixture = CreateFixture();
        var platform = new RecordingPlatform();
        var gate = new RecordingGate();
        var opener = new WindowsCreatedBackupFolderOpener(
            new Win32RootIdentityResolver(),
            fixture.HostIdentity,
            gate,
            platform);
        string[] before = Directory
            .GetFileSystemEntries(fixture.BackupDirectory)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        CreatedBackupFolderOpenResult result =
            await opener.OpenAsync(
                fixture.Created,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            CreatedBackupFolderOpenOutcome.Requested,
            result.Outcome);
        Assert.Null(result.FailureCode);
        Assert.Equal(
            fixture.BackupDirectory,
            Assert.Single(platform.RequestedDirectories));
        Assert.Equal(1, platform.LaunchCalls);
        Assert.Equal(
            fixture.BackupDirectory,
            Assert.Single(platform.LaunchedFolders).Path);
        Assert.Equal(1, gate.BeginCalls);
        Assert.Equal(0, gate.ActiveLeases);
        Assert.Equal(
            fixture.ManifestBytes,
            await File.ReadAllBytesAsync(
                fixture.ManifestPath,
                TestContext.Current.CancellationToken));
        Assert.Equal(
            before,
            Directory.GetFileSystemEntries(fixture.BackupDirectory)
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToArray());
    }

    [Fact]
    public async Task Accepts_volume_guid_alias_for_the_same_local_directory()
    {
        Fixture fixture = CreateFixture();
        string canonicalDirectory;
        using (RootIdentityProbeResult probe =
               new Win32RootIdentityResolver().Probe(
                   fixture.BackupDirectory))
        {
            Assert.Equal(
                RootIdentityProbeState.VerifiedExistingDirectory,
                probe.State);
            canonicalDirectory = Path.TrimEndingDirectorySeparator(
                probe.Handle!.Snapshot.CanonicalPath);
        }

        UserDataBackupCreationResult aliased = fixture.Created with
        {
            BackupDirectory = canonicalDirectory,
            ManifestPath = Path.Combine(
                canonicalDirectory,
                "manifest.json"),
            ManifestChecksumPath = Path.Combine(
                canonicalDirectory,
                "manifest.sha256")
        };
        var platform = new RecordingPlatform();
        var opener = new WindowsCreatedBackupFolderOpener(
            new Win32RootIdentityResolver(),
            fixture.HostIdentity,
            new RecordingGate(),
            platform);

        CreatedBackupFolderOpenResult result =
            await opener.OpenAsync(
                aliased,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            CreatedBackupFolderOpenOutcome.Requested,
            result.Outcome);
        string requested = Assert.Single(platform.RequestedDirectories);
        Assert.False(requested.StartsWith(
            @"\\?\Volume{",
            StringComparison.OrdinalIgnoreCase));
        var resolver = new Win32RootIdentityResolver();
        using RootIdentityProbeResult requestedProbe =
            resolver.Probe(requested);
        using RootIdentityProbeResult canonicalProbe =
            resolver.Probe(canonicalDirectory);
        Assert.Equal(
            RootIdentityProbeState.VerifiedExistingDirectory,
            requestedProbe.State);
        Assert.Equal(
            canonicalProbe.Handle!.Snapshot.Identity,
            requestedProbe.Handle!.Snapshot.Identity);
        Assert.Equal(
            canonicalProbe.Handle.Snapshot.CanonicalPath,
            requestedProbe.Handle.Snapshot.CanonicalPath);
        Assert.Equal(1, platform.LaunchCalls);
    }

    [Fact]
    public async Task Opens_long_created_backup_through_verified_drive_alias_when_canonical_volume_path_exceeds_winrt_limit()
    {
        Fixture fixture = CreateLongCanonicalFixture();
        try
        {
            using (RootIdentityProbeResult canonicalProbe =
                   new Win32RootIdentityResolver().Probe(
                       fixture.Created.BackupDirectory))
            {
                Assert.Equal(
                    RootIdentityProbeState.VerifiedExistingDirectory,
                    canonicalProbe.State);
                Assert.True(
                    canonicalProbe.Handle!.Snapshot.CanonicalPath.Length > 260);
            }

            var platform = new RecordingPlatform
            {
                UseRealStorageFolder = true
            };
            var gate = new RecordingGate();
            var opener = new WindowsCreatedBackupFolderOpener(
                new Win32RootIdentityResolver(),
                fixture.HostIdentity,
                gate,
                platform);

            CreatedBackupFolderOpenResult result =
                await opener.OpenAsync(
                    fixture.Created,
                    TestContext.Current.CancellationToken);

            Assert.Equal(
                CreatedBackupFolderOpenOutcome.Requested,
                result.Outcome);
            Assert.Null(result.FailureCode);
            Assert.Equal(1, platform.LaunchCalls);
            Assert.Equal(1, gate.BeginCalls);
            Assert.Equal(0, gate.ActiveLeases);
            string requested = Assert.Single(platform.RequestedDirectories);
            Assert.False(requested.StartsWith(
                @"\\?\Volume{",
                StringComparison.OrdinalIgnoreCase));
            Assert.True(
                requested.Length >= 3
                && char.IsAsciiLetter(requested[0])
                && requested[1] == ':'
                && requested[2] == '\\');
            Assert.True(StringComparer.OrdinalIgnoreCase.Equals(
                Path.GetFullPath(fixture.BackupDirectory),
                Path.GetFullPath(requested)));
            Assert.True(StringComparer.OrdinalIgnoreCase.Equals(
                Path.GetFullPath(fixture.BackupDirectory),
                Path.GetFullPath(Assert.Single(platform.LaunchedFolders).Path)));
        }
        finally
        {
            Directory.Delete(fixture.RootDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Rejects_wrong_alias_for_same_named_other_backup_before_acquisition_or_launch()
    {
        Fixture fixture = CreateLongCanonicalFixture();
        try
        {
            string otherDirectory = Path.Combine(
                fixture.RootDirectory,
                "OtherBackupRoot",
                "Created Backup");
            Directory.CreateDirectory(otherDirectory);
            var platform = new RecordingPlatform();
            var gate = new RecordingGate();
            var opener = new WindowsCreatedBackupFolderOpener(
                new Win32RootIdentityResolver(),
                fixture.HostIdentity,
                gate,
                platform,
                resolveStorageFolderAlias: _ => otherDirectory);

            CreatedBackupFolderOpenResult result =
                await opener.OpenAsync(
                    fixture.Created,
                    TestContext.Current.CancellationToken);

            Assert.Equal(
                CreatedBackupFolderOpenOutcome.Unavailable,
                result.Outcome);
            Assert.Equal("backup_folder.unavailable", result.FailureCode);
            Assert.Empty(platform.RequestedDirectories);
            Assert.Equal(0, platform.LaunchCalls);
            Assert.Equal(0, gate.BeginCalls);
        }
        finally
        {
            Directory.Delete(fixture.RootDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Revalidates_real_winrt_folder_for_same_named_other_backup_without_launch()
    {
        Fixture fixture = CreateLongCanonicalFixture();
        try
        {
            string otherDirectory = Path.Combine(
                fixture.RootDirectory,
                "OtherBackupRoot",
                "Created Backup");
            Directory.CreateDirectory(otherDirectory);
            var platform = new RecordingPlatform
            {
                GetFolderOverride = async (_, token) =>
                    await new WindowsCreatedBackupFolderPlatform()
                        .GetFolderAsync(otherDirectory, token)
            };
            var gate = new RecordingGate();
            var opener = new WindowsCreatedBackupFolderOpener(
                new Win32RootIdentityResolver(),
                fixture.HostIdentity,
                gate,
                platform);

            CreatedBackupFolderOpenResult result =
                await opener.OpenAsync(
                    fixture.Created,
                    TestContext.Current.CancellationToken);

            Assert.Equal(
                CreatedBackupFolderOpenOutcome.Unavailable,
                result.Outcome);
            Assert.Single(platform.RequestedDirectories);
            Assert.Equal(0, platform.LaunchCalls);
            Assert.Equal(0, gate.BeginCalls);
        }
        finally
        {
            Directory.Delete(fixture.RootDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Real_winrt_long_folder_acquisition_with_gate_rejection_never_launches()
    {
        Fixture fixture = CreateLongCanonicalFixture();
        try
        {
            var gate = new RecordingGate();
            var platform = new RecordingPlatform
            {
                GetFolderOverride = async (path, token) =>
                {
                    ICreatedBackupFolderHandle folder =
                        await new WindowsCreatedBackupFolderPlatform()
                            .GetFolderAsync(path, token);
                    gate.Accepting = false;
                    return folder;
                }
            };
            var opener = new WindowsCreatedBackupFolderOpener(
                new Win32RootIdentityResolver(),
                fixture.HostIdentity,
                gate,
                platform);

            CreatedBackupFolderOpenResult result =
                await opener.OpenAsync(
                    fixture.Created,
                    TestContext.Current.CancellationToken);

            Assert.Equal(
                CreatedBackupFolderOpenOutcome.Rejected,
                result.Outcome);
            Assert.Equal("backup_folder.request_rejected", result.FailureCode);
            Assert.Single(platform.RequestedDirectories);
            Assert.Equal(1, gate.BeginCalls);
            Assert.Equal(0, gate.ActiveLeases);
            Assert.Equal(0, platform.LaunchCalls);
        }
        finally
        {
            Directory.Delete(fixture.RootDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Host_identity_must_match_the_manifest_source_space()
    {
        SpaceId first = SpaceId.Parse(
            "11111111-2222-4333-8444-aaaaabcdef12");
        SpaceId second = SpaceId.Parse(
            "22222222-2222-4333-8444-bbbbabcdef12");
        var host = new DesktopSpaceIdentity(
            SpaceContext(first, @"C:\spaces\first", "Duplicate"));
        Fixture matching = CreateFixture(
            host,
            Manifest(
                "assigned",
                first.ToString(),
                Guid.NewGuid()));
        var matchingPlatform = new RecordingPlatform();
        var matchingOpener = new WindowsCreatedBackupFolderOpener(
            new Win32RootIdentityResolver(),
            host,
            new RecordingGate(),
            matchingPlatform);
        Assert.Equal(
            CreatedBackupFolderOpenOutcome.Requested,
            (await matchingOpener.OpenAsync(
                matching.Created,
                TestContext.Current.CancellationToken)).Outcome);

        Fixture otherSpace = CreateFixture(
            host,
            Manifest(
                "assigned",
                second.ToString(),
                Guid.NewGuid()));
        var mismatchedPlatform = new RecordingPlatform();
        var mismatchedGate = new RecordingGate();
        var mismatchedOpener = new WindowsCreatedBackupFolderOpener(
            new Win32RootIdentityResolver(),
            host,
            mismatchedGate,
            mismatchedPlatform);
        CreatedBackupFolderOpenResult rejected =
            await mismatchedOpener.OpenAsync(
                otherSpace.Created,
                TestContext.Current.CancellationToken);
        Assert.Equal(
            CreatedBackupFolderOpenOutcome.Unavailable,
            rejected.Outcome);
        Assert.Equal(0, mismatchedPlatform.LaunchCalls);
        Assert.Equal(0, mismatchedGate.BeginCalls);

        Fixture legacyResult = CreateFixture(
            new DesktopSpaceIdentity(null));
        var legacyHostPlatform = new RecordingPlatform();
        var legacyHostOpener = new WindowsCreatedBackupFolderOpener(
            new Win32RootIdentityResolver(),
            host,
            new RecordingGate(),
            legacyHostPlatform);
        Assert.Equal(
            CreatedBackupFolderOpenOutcome.Unavailable,
            (await legacyHostOpener.OpenAsync(
                legacyResult.Created,
                TestContext.Current.CancellationToken)).Outcome);
        Assert.Equal(0, legacyHostPlatform.LaunchCalls);
    }

    [Fact]
    public async Task Rejects_invalid_relative_network_noncanonical_or_changed_targets_before_launch()
    {
        Fixture fixture = CreateFixture();
        var platform = new RecordingPlatform();
        var gate = new RecordingGate();
        var opener = new WindowsCreatedBackupFolderOpener(
            new Win32RootIdentityResolver(),
            fixture.HostIdentity,
            gate,
            platform);
        string root = Path.GetPathRoot(fixture.BackupDirectory)
            ?? throw new InvalidOperationException("No path root.");
        UserDataBackupCreationResult[] invalid =
        [
            fixture.Created with
            {
                ManifestSha256 = new string('0', 64)
            },
            fixture.Created with
            {
                ManifestPath = Path.Combine(
                    fixture.BackupDirectory,
                    "other.json")
            },
            fixture.Created with
            {
                BackupDirectory = @"relative\backup",
                ManifestPath = @"relative\backup\manifest.json"
            },
            fixture.Created with
            {
                BackupDirectory =
                    @"\\server\share\backup",
                ManifestPath =
                    @"\\server\share\backup\manifest.json"
            },
            fixture.Created with
            {
                BackupDirectory = root,
                ManifestPath = Path.Combine(root, "manifest.json")
            },
            fixture.Created with
            {
                BackupDirectory =
                    fixture.BackupDirectory + @"\nested\..",
                ManifestPath = fixture.ManifestPath
            },
            fixture.Created with
            {
                Manifest = fixture.Created.Manifest with
                {
                    BackupId = Guid.NewGuid()
                }
            }
        ];
        foreach (UserDataBackupCreationResult candidate in invalid)
        {
            CreatedBackupFolderOpenResult result =
                await opener.OpenAsync(
                    candidate,
                    TestContext.Current.CancellationToken);
            Assert.Equal(
                CreatedBackupFolderOpenOutcome.Unavailable,
                result.Outcome);
            Assert.Equal("backup_folder.unavailable", result.FailureCode);
        }

        Assert.Equal(0, platform.LaunchCalls);
        Assert.Equal(0, gate.BeginCalls);

        Fixture missing = CreateFixture(writeManifest: false);
        var missingOpener = new WindowsCreatedBackupFolderOpener(
            new Win32RootIdentityResolver(),
            missing.HostIdentity,
            new RecordingGate(),
            platform);
        Assert.Equal(
            CreatedBackupFolderOpenOutcome.Unavailable,
            (await missingOpener.OpenAsync(
                missing.Created,
                TestContext.Current.CancellationToken)).Outcome);

        Fixture replaced = CreateFixture();
        UserDataBackupManifest replacement = Manifest(
            backupId: Guid.NewGuid());
        await File.WriteAllBytesAsync(
            replaced.ManifestPath,
            UserDataBackupManifestJson.Serialize(replacement),
            TestContext.Current.CancellationToken);
        var replacedOpener = new WindowsCreatedBackupFolderOpener(
            new Win32RootIdentityResolver(),
            replaced.HostIdentity,
            new RecordingGate(),
            platform);
        Assert.Equal(
            CreatedBackupFolderOpenOutcome.Unavailable,
            (await replacedOpener.OpenAsync(
                replaced.Created,
                TestContext.Current.CancellationToken)).Outcome);

        Fixture malformed = CreateFixture(writeManifest: false);
        byte[] malformedBytes = [123, 34, 98, 114, 111, 107, 101, 110];
        await File.WriteAllBytesAsync(
            malformed.ManifestPath,
            malformedBytes,
            TestContext.Current.CancellationToken);
        UserDataBackupCreationResult malformedResult =
            malformed.Created with
            {
                ManifestSha256 = Convert.ToHexString(
                    SHA256.HashData(malformedBytes))
            };
        var malformedOpener = new WindowsCreatedBackupFolderOpener(
            new Win32RootIdentityResolver(),
            malformed.HostIdentity,
            new RecordingGate(),
            platform);
        Assert.Equal(
            CreatedBackupFolderOpenOutcome.Unavailable,
            (await malformedOpener.OpenAsync(
                malformedResult,
                TestContext.Current.CancellationToken)).Outcome);
        Assert.Equal(0, platform.LaunchCalls);
    }

    [Fact]
    public async Task Rejects_same_directory_and_manifest_attributes_with_reparse_flag()
    {
        Fixture fixture = CreateFixture();
        FileAttributes directoryAttributes =
            File.GetAttributes(fixture.BackupDirectory);
        FileAttributes parentAttributes =
            File.GetAttributes(fixture.RootDirectory);
        FileAttributes manifestAttributes =
            File.GetAttributes(fixture.ManifestPath);
        Assert.True(
            (directoryAttributes & FileAttributes.Directory) != 0);
        Assert.True(
            (directoryAttributes & FileAttributes.ReparsePoint) == 0);
        Assert.True(
            (parentAttributes & FileAttributes.Directory) != 0);
        Assert.True(
            (parentAttributes & FileAttributes.ReparsePoint) == 0);
        Assert.True(
            (manifestAttributes & FileAttributes.Directory) == 0);
        Assert.True(
            (manifestAttributes & FileAttributes.ReparsePoint) == 0);

        var directoryPlatform = new RecordingPlatform();
        var directoryGate = new RecordingGate();
        var directoryOpener = new WindowsCreatedBackupFolderOpener(
            new Win32RootIdentityResolver(),
            fixture.HostIdentity,
            directoryGate,
            directoryPlatform,
            path => StringComparer.OrdinalIgnoreCase.Equals(
                    path,
                    fixture.BackupDirectory)
                ? directoryAttributes | FileAttributes.ReparsePoint
                : File.GetAttributes(path));
        CreatedBackupFolderOpenResult directoryResult =
            await directoryOpener.OpenAsync(
                fixture.Created,
                TestContext.Current.CancellationToken);
        Assert.Equal(
            CreatedBackupFolderOpenOutcome.Unavailable,
            directoryResult.Outcome);
        Assert.Equal(0, directoryPlatform.LaunchCalls);
        Assert.Equal(0, directoryGate.BeginCalls);

        var parentPlatform = new RecordingPlatform();
        var parentGate = new RecordingGate();
        var parentOpener = new WindowsCreatedBackupFolderOpener(
            new Win32RootIdentityResolver(),
            fixture.HostIdentity,
            parentGate,
            parentPlatform,
            path => StringComparer.OrdinalIgnoreCase.Equals(
                    path,
                    fixture.RootDirectory)
                ? parentAttributes | FileAttributes.ReparsePoint
                : File.GetAttributes(path));
        CreatedBackupFolderOpenResult parentResult =
            await parentOpener.OpenAsync(
                fixture.Created,
                TestContext.Current.CancellationToken);
        Assert.Equal(
            CreatedBackupFolderOpenOutcome.Unavailable,
            parentResult.Outcome);
        Assert.Equal(0, parentPlatform.LaunchCalls);
        Assert.Equal(0, parentGate.BeginCalls);

        var manifestPlatform = new RecordingPlatform();
        var manifestGate = new RecordingGate();
        var manifestOpener = new WindowsCreatedBackupFolderOpener(
            new Win32RootIdentityResolver(),
            fixture.HostIdentity,
            manifestGate,
            manifestPlatform,
            path => StringComparer.OrdinalIgnoreCase.Equals(
                    path,
                    fixture.ManifestPath)
                ? manifestAttributes | FileAttributes.ReparsePoint
                : File.GetAttributes(path));
        CreatedBackupFolderOpenResult manifestResult =
            await manifestOpener.OpenAsync(
                fixture.Created,
                TestContext.Current.CancellationToken);
        Assert.Equal(
            CreatedBackupFolderOpenOutcome.Unavailable,
            manifestResult.Outcome);
        Assert.Equal(0, manifestPlatform.LaunchCalls);
        Assert.Equal(0, manifestGate.BeginCalls);
    }

    [Fact]
    public async Task Revalidates_the_resolved_folder_against_the_pinned_directory()
    {
        Fixture fixture = CreateFixture();
        string otherDirectory = Path.Combine(
            fixture.RootDirectory,
            "Other");
        Directory.CreateDirectory(otherDirectory);
        var platform = new RecordingPlatform
        {
            GetFolderOverride = (_, _) =>
                Task.FromResult<ICreatedBackupFolderHandle>(
                    new FakeFolderHandle(otherDirectory))
        };
        var gate = new RecordingGate();
        var opener = new WindowsCreatedBackupFolderOpener(
            new Win32RootIdentityResolver(),
            fixture.HostIdentity,
            gate,
            platform);

        CreatedBackupFolderOpenResult result =
            await opener.OpenAsync(
                fixture.Created,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            CreatedBackupFolderOpenOutcome.Unavailable,
            result.Outcome);
        Assert.Single(platform.RequestedDirectories);
        Assert.Equal(0, platform.LaunchCalls);
        Assert.Equal(0, gate.BeginCalls);

        var noncanonicalPlatform = new RecordingPlatform
        {
            GetFolderOverride = (_, _) =>
                Task.FromResult<ICreatedBackupFolderHandle>(
                    new FakeFolderHandle(
                        fixture.BackupDirectory
                        + @"\nested\.."))
        };
        var noncanonicalOpener =
            new WindowsCreatedBackupFolderOpener(
                new Win32RootIdentityResolver(),
                fixture.HostIdentity,
                gate,
                noncanonicalPlatform);
        Assert.Equal(
            CreatedBackupFolderOpenOutcome.Unavailable,
            (await noncanonicalOpener.OpenAsync(
                fixture.Created,
                TestContext.Current.CancellationToken)).Outcome);
        Assert.Equal(0, noncanonicalPlatform.LaunchCalls);
    }

    [Fact]
    public async Task Pins_manifest_while_folder_identity_is_acquired()
    {
        Fixture fixture = CreateFixture();
        bool replacementBlocked = false;
        var platform = new RecordingPlatform
        {
            GetFolderOverride = async (path, _) =>
            {
                await Task.Yield();
                try
                {
                    using var writer = new FileStream(
                        fixture.ManifestPath,
                        FileMode.Open,
                        FileAccess.Write,
                        FileShare.ReadWrite | FileShare.Delete);
                    writer.WriteByte(0);
                }
                catch (IOException)
                {
                    replacementBlocked = true;
                }

                return new FakeFolderHandle(path);
            }
        };
        var opener = new WindowsCreatedBackupFolderOpener(
            new Win32RootIdentityResolver(),
            fixture.HostIdentity,
            new RecordingGate(),
            platform);

        CreatedBackupFolderOpenResult result =
            await opener.OpenAsync(
                fixture.Created,
                TestContext.Current.CancellationToken);

        Assert.True(replacementBlocked);
        Assert.Equal(
            CreatedBackupFolderOpenOutcome.Requested,
            result.Outcome);
        Assert.Equal(1, platform.LaunchCalls);
        Assert.Equal(
            fixture.ManifestBytes,
            await File.ReadAllBytesAsync(
                fixture.ManifestPath,
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Cancellation_during_folder_acquisition_never_launches()
    {
        Fixture fixture = CreateFixture();
        var acquired =
            new TaskCompletionSource<ICreatedBackupFolderHandle>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var started =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var platform = new RecordingPlatform
        {
            GetFolderOverride = async (_, _) =>
            {
                started.TrySetResult();
                return await acquired.Task;
            }
        };
        var gate = new RecordingGate();
        var opener = new WindowsCreatedBackupFolderOpener(
            new Win32RootIdentityResolver(),
            fixture.HostIdentity,
            gate,
            platform);
        using var cancellation = new CancellationTokenSource();

        Task<CreatedBackupFolderOpenResult> opening =
            opener.OpenAsync(fixture.Created, cancellation.Token);
        await started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        cancellation.Cancel();
        acquired.SetResult(
            new FakeFolderHandle(fixture.BackupDirectory));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => opening);
        Assert.Equal(0, platform.LaunchCalls);
        Assert.Equal(0, gate.BeginCalls);
    }

    [Fact]
    public async Task Host_gate_rejection_after_folder_acquisition_never_launches()
    {
        Fixture fixture = CreateFixture();
        var gate = new RecordingGate();
        var platform = new RecordingPlatform
        {
            GetFolderOverride = async (path, _) =>
            {
                await Task.Yield();
                gate.Accepting = false;
                return new FakeFolderHandle(path);
            }
        };
        var opener = new WindowsCreatedBackupFolderOpener(
            new Win32RootIdentityResolver(),
            fixture.HostIdentity,
            gate,
            platform);

        CreatedBackupFolderOpenResult result =
            await opener.OpenAsync(
                fixture.Created,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            CreatedBackupFolderOpenOutcome.Rejected,
            result.Outcome);
        Assert.Equal(
            "backup_folder.request_rejected",
            result.FailureCode);
        Assert.Equal(1, gate.BeginCalls);
        Assert.Equal(0, gate.ActiveLeases);
        Assert.Equal(0, platform.LaunchCalls);
    }

    [Fact]
    public async Task System_false_exception_and_ui_gate_rejection_are_not_success()
    {
        Fixture fixture = CreateFixture();
        var platform = new RecordingPlatform
        {
            LaunchResult = false
        };
        var gate = new RecordingGate();
        var opener = new WindowsCreatedBackupFolderOpener(
            new Win32RootIdentityResolver(),
            fixture.HostIdentity,
            gate,
            platform);

        CreatedBackupFolderOpenResult denied =
            await opener.OpenAsync(
                fixture.Created,
                TestContext.Current.CancellationToken);
        Assert.Equal(
            CreatedBackupFolderOpenOutcome.Failed,
            denied.Outcome);
        Assert.Equal("backup_folder.launch_failed", denied.FailureCode);
        Assert.Equal(0, gate.ActiveLeases);

        platform.LaunchResult = true;
        platform.LaunchError = new IOException("launcher failed");
        CreatedBackupFolderOpenResult failed =
            await opener.OpenAsync(
                fixture.Created,
                TestContext.Current.CancellationToken);
        Assert.Equal(
            CreatedBackupFolderOpenOutcome.Failed,
            failed.Outcome);
        Assert.Equal("backup_folder.launch_failed", failed.FailureCode);
        Assert.Equal(0, gate.ActiveLeases);

        platform.LaunchError = null;
        gate.Accepting = false;
        int launchesBeforeRejection = platform.LaunchCalls;
        CreatedBackupFolderOpenResult rejected =
            await opener.OpenAsync(
                fixture.Created,
                TestContext.Current.CancellationToken);
        Assert.Equal(
            CreatedBackupFolderOpenOutcome.Rejected,
            rejected.Outcome);
        Assert.Equal(
            "backup_folder.request_rejected",
            rejected.FailureCode);
        Assert.Equal(
            launchesBeforeRejection,
            platform.LaunchCalls);
        Assert.Equal(0, gate.ActiveLeases);
    }

    private static Fixture CreateFixture(
        DesktopSpaceIdentity? hostIdentity = null,
        UserDataBackupManifest? manifest = null,
        bool writeManifest = true)
    {
        DesktopSpaceIdentity host =
            hostIdentity ?? new DesktopSpaceIdentity(null);
        var root = Directory.CreateTempSubdirectory("n39-");
        string backupDirectory = Path.Combine(
            root.FullName,
            "Created Backup");
        Directory.CreateDirectory(backupDirectory);
        UserDataBackupManifest actualManifest = manifest
            ?? (host.ManagedContext is { } managed
                ? Manifest(
                    "assigned",
                    managed.SpaceId.ToString(),
                    Guid.NewGuid())
                : Manifest(
                    backupId: Guid.NewGuid()));
        byte[] bytes =
            UserDataBackupManifestJson.Serialize(actualManifest);
        string manifestPath = Path.Combine(
            backupDirectory,
            "manifest.json");
        if (writeManifest)
        {
            File.WriteAllBytes(manifestPath, bytes);
        }

        string sha256 = Convert.ToHexString(SHA256.HashData(bytes));
        var created = new UserDataBackupCreationResult(
            backupDirectory,
            manifestPath,
            Path.Combine(backupDirectory, "manifest.sha256"),
            sha256,
            actualManifest);
        return new(
            root.FullName,
            backupDirectory,
            manifestPath,
            bytes,
            created,
            host);
    }

    private static Fixture CreateLongCanonicalFixture()
    {
        const string backupLeaf = "Created Backup";
        const int targetDriveBackupLength = 240;
        DesktopSpaceIdentity host = new(null);
        DirectoryInfo root =
            Directory.CreateTempSubdirectory("n39-long-canonical-");
        try
        {
            int parentLength =
                targetDriveBackupLength - 1 - backupLeaf.Length;
            int paddingLength =
                parentLength - root.FullName.Length - 1;
            Assert.InRange(paddingLength, 1, 200);
            string parent = Path.Combine(
                root.FullName,
                new string('p', paddingLength));
            Directory.CreateDirectory(parent);
            string backupDirectory = Path.Combine(parent, backupLeaf);
            Directory.CreateDirectory(backupDirectory);
            Assert.True(backupDirectory.Length < 260);

            string canonicalDirectory;
            using (RootIdentityProbeResult probe =
                   new Win32RootIdentityResolver().Probe(backupDirectory))
            {
                Assert.Equal(
                    RootIdentityProbeState.VerifiedExistingDirectory,
                    probe.State);
                canonicalDirectory = Path.TrimEndingDirectorySeparator(
                    probe.Handle!.Snapshot.CanonicalPath);
            }
            Assert.True(canonicalDirectory.Length > 260);

            UserDataBackupManifest actualManifest =
                Manifest(backupId: Guid.NewGuid());
            byte[] bytes =
                UserDataBackupManifestJson.Serialize(actualManifest);
            string canonicalManifest = Path.Combine(
                canonicalDirectory,
                "manifest.json");
            File.WriteAllBytes(canonicalManifest, bytes);
            string sha256 = Convert.ToHexString(SHA256.HashData(bytes));
            var created = new UserDataBackupCreationResult(
                canonicalDirectory,
                canonicalManifest,
                Path.Combine(canonicalDirectory, "manifest.sha256"),
                sha256,
                actualManifest);
            return new Fixture(
                root.FullName,
                backupDirectory,
                Path.Combine(backupDirectory, "manifest.json"),
                bytes,
                created,
                host);
        }
        catch
        {
            Directory.Delete(root.FullName, recursive: true);
            throw;
        }
    }

    private static UserDataBackupManifest Manifest(
        string sourceSpaceState = "legacy-unassigned",
        string? sourceSpaceId = null,
        Guid? backupId = null) =>
        new(
            UserDataBackupSchema.Name,
            UserDataBackupSchema.Version,
            backupId ?? Guid.NewGuid(),
            UserDataBackupCompleteness.CompletePersistentMetadata,
            false,
            DateTimeOffset.Parse("2026-12-15T10:00:00Z"),
            "test",
            "test",
            sourceSpaceState,
            sourceSpaceId,
            new UserDataBackupDatabaseManifest(
                "database/media-desktop.db",
                1,
                new string('A', 64),
                [],
                []),
            [],
            [],
            [],
            [],
            new UserDataBackupCheckResult(
                "integrity_check",
                true,
                "ok"),
            new UserDataBackupCheckResult(
                "foreign_key_check",
                true,
                "ok"));

    private static SpaceContext SpaceContext(
        SpaceId id,
        string root,
        string displayName) =>
        new(
            new SpaceDescriptor(id, displayName),
            new RootIdentitySnapshot(
                new RootIdentity(1, new string('A', 32)),
                root,
                [new RootIdentity(2, new string('B', 32))],
                ancestryVerified: true),
            new string('C', 64));

    private sealed record Fixture(
        string RootDirectory,
        string BackupDirectory,
        string ManifestPath,
        byte[] ManifestBytes,
        UserDataBackupCreationResult Created,
        DesktopSpaceIdentity HostIdentity);

    private sealed record FakeFolderHandle(string Path)
        : ICreatedBackupFolderHandle;

    private sealed class RecordingPlatform
        : ICreatedBackupFolderPlatform
    {
        public List<string> RequestedDirectories { get; } = [];

        public List<ICreatedBackupFolderHandle> LaunchedFolders
        {
            get;
        } = [];

        public Func<string, CancellationToken,
            Task<ICreatedBackupFolderHandle>>? GetFolderOverride
        {
            get;
            set;
        }

        public bool LaunchResult { get; set; } = true;

        public bool UseRealStorageFolder { get; set; }

        public Exception? LaunchError { get; set; }

        public int LaunchCalls { get; private set; }

        public async Task<ICreatedBackupFolderHandle> GetFolderAsync(
            string backupDirectory,
            CancellationToken cancellationToken)
        {
            RequestedDirectories.Add(backupDirectory);
            if (UseRealStorageFolder)
            {
                return await new WindowsCreatedBackupFolderPlatform()
                    .GetFolderAsync(backupDirectory, cancellationToken);
            }
            if (GetFolderOverride is not null)
            {
                return await GetFolderOverride(
                    backupDirectory,
                    cancellationToken);
            }

            return new FakeFolderHandle(backupDirectory);
        }

        public Task<bool> LaunchFolderAsync(
            ICreatedBackupFolderHandle folder)
        {
            LaunchCalls++;
            LaunchedFolders.Add(folder);
            if (LaunchError is not null)
                throw LaunchError;
            return Task.FromResult(LaunchResult);
        }
    }

    private sealed class RecordingGate : IUiWriteGate
    {
        public bool Accepting { get; set; } = true;

        public int BeginCalls { get; private set; }

        public int ActiveLeases { get; private set; }

        public IMediaOperationLease Begin(
            CancellationToken cancellationToken)
        {
            BeginCalls++;
            cancellationToken.ThrowIfCancellationRequested();
            if (!Accepting)
                throw new MediaOperationRejectedException();
            ActiveLeases++;
            return new Lease(this);
        }

        public void StopAccepting() => Accepting = false;

        private sealed class Lease(RecordingGate owner)
            : IMediaOperationLease
        {
            public CancellationToken CancellationToken =>
                CancellationToken.None;

            public ValueTask DisposeAsync()
            {
                owner.ActiveLeases--;
                return ValueTask.CompletedTask;
            }
        }
    }
}
