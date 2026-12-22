using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Spaces;

public sealed class ManagedSpaceRenameOwnedTests
{
    [Fact]
    public async Task Rename_changes_only_target_metadata_and_preserves_identity_and_database()
    {
        using Scenario scenario =
            await Scenario.CreateAsync();
        byte[] databaseBefore = File.ReadAllBytes(
            DatabasePath(scenario.Target));
        SpaceRegistryDocument registryBefore =
            scenario.Fixture.ReadRegistry();
        SpaceRootRegistration currentBefore =
            registryBefore.Ownerships.Single(owner =>
                owner.SpaceId
                    == scenario.Current.SpaceId);

        ManagedSpaceRenamePreview preview =
            await scenario.Coordinator.PreviewRenameAsync(
                scenario.Current.SpaceId,
                scenario.Target.SpaceId,
                "Renamed Target",
                TestContext.Current.CancellationToken);
        ManagedSpaceRenameResult result =
            await scenario.Coordinator.RenameAsync(
                preview.ToRequest(),
                TestContext.Current.CancellationToken);

        Assert.True(result.Completed, result.Code);
        Assert.False(result.RecoveryRequired);
        Assert.Equal(
            scenario.Target.SpaceId,
            result.TargetSpaceId);
        SpaceContext renamed =
            ReadContext(scenario.Target);
        Assert.Equal(
            scenario.Target.SpaceId,
            renamed.SpaceId);
        Assert.Equal(
            scenario.Target.DataRoot.Identity,
            renamed.DataRoot.Identity);
        Assert.Equal(
            scenario.Target.DataRoot.CanonicalPath,
            renamed.DataRoot.CanonicalPath);
        Assert.Equal(
            "Renamed Target",
            renamed.Descriptor.DisplayName);
        Assert.Equal(
            databaseBefore,
            File.ReadAllBytes(DatabasePath(scenario.Target)));

        SpaceRegistryDocument registryAfter =
            scenario.Fixture.ReadRegistry();
        SpaceRootRegistration currentAfter =
            registryAfter.Ownerships.Single(owner =>
                owner.SpaceId
                    == scenario.Current.SpaceId);
        SpaceRootRegistration targetAfter =
            registryAfter.Ownerships.Single(owner =>
                owner.SpaceId
                    == scenario.Target.SpaceId);
        Assert.Equal(currentBefore, currentAfter);
        Assert.Equal(
            scenario.Target.DataRoot.CanonicalPath,
            targetAfter.CanonicalPath);
        Assert.Equal(
            scenario.Target.DataRoot.Identity,
            targetAfter.Identity);
        Assert.Equal(
            renamed.DescriptorSha256,
            targetAfter.DescriptorSha256);
        Assert.Equal(
            registryBefore.WriterSessions.Count,
            registryAfter.WriterSessions.Count);
        for (int index = 0;
            index < registryBefore.WriterSessions.Count;
            index++)
        {
            Assert.True(
                SpaceRegistryV3Document.SameWriter(
                    registryBefore.WriterSessions[index],
                    registryAfter.WriterSessions[index]));
        }
        Assert.False(File.Exists(
            IntentPath(
                scenario.Fixture.Location,
                scenario.Target.SpaceId)));

        SpaceCatalogSnapshot catalog =
            await scenario.Coordinator.ReadCatalogAsync(
                TestContext.Current.CancellationToken);
        SpaceCatalogEntry targetEntry =
            Assert.Single(
                catalog.Entries,
                entry => entry.SpaceId
                    == scenario.Target.SpaceId);
        Assert.Equal(
            SpaceCatalogEntryState.Ready,
            targetEntry.State);
        Assert.Equal(
            "Renamed Target",
            targetEntry.VerifiedDisplayName);
        Assert.Null(targetEntry.PendingRename);
    }

    [Fact]
    public async Task Target_database_lock_rejects_preview_without_writing_intent()
    {
        using Scenario scenario =
            await Scenario.CreateAsync();
        using var targetWriter = new FileStream(
            DatabasePath(scenario.Target),
            FileMode.Open,
            FileAccess.Read,
            FileShare.None);

        ManagedSpaceRenameException failure =
            await Assert.ThrowsAsync<
                ManagedSpaceRenameException>(
                async () =>
                    await scenario.Coordinator.PreviewRenameAsync(
                        scenario.Current.SpaceId,
                        scenario.Target.SpaceId,
                        "Blocked Rename",
                        TestContext.Current
                            .CancellationToken));

        Assert.Equal(
            "space.rename.target_active",
            failure.Code);
        Assert.False(File.Exists(
            IntentPath(
                scenario.Fixture.Location,
                scenario.Target.SpaceId)));
        Assert.Equal(
            "Target",
            ReadContext(scenario.Target)
                .Descriptor.DisplayName);
    }

    [Fact]
    public async Task Registry_change_after_preview_rejects_the_old_request()
    {
        using Scenario scenario =
            await Scenario.CreateAsync();
        ManagedSpaceRenamePreview preview =
            await scenario.Coordinator.PreviewRenameAsync(
                scenario.Current.SpaceId,
                scenario.Target.SpaceId,
                "Renamed Target",
                TestContext.Current.CancellationToken);
        using IRootClaimLease auxiliaryLease =
            await scenario.Coordinator.AcquireAsync(
                Scenario.Open(scenario.Auxiliary),
                TestContext.Current.CancellationToken);
        Assert.True(
            scenario.Fixture.ReadRegistry().Generation
                > preview.BaseRegistryGeneration);

        ManagedSpaceRenameException stale =
            await Assert.ThrowsAsync<
                ManagedSpaceRenameException>(
                async () =>
                    await scenario.Coordinator.RenameAsync(
                        preview.ToRequest(),
                        TestContext.Current
                            .CancellationToken));

        Assert.Equal(
            "space.rename.preview_stale",
            stale.Code);
        Assert.False(File.Exists(
            IntentPath(
                scenario.Fixture.Location,
                scenario.Target.SpaceId)));
        Assert.Equal(
            "Target",
            ReadContext(scenario.Target)
                .Descriptor.DisplayName);
    }

    [Fact]
    public async Task Rename_preserves_a_v3_registry_envelope()
    {
        using Scenario scenario =
            await Scenario.CreateAsync();
        string registryPath = Path.Combine(
            scenario.Fixture.Location.NamespaceDirectory,
            SpaceRegistryFile.RegistryFileName);
        byte[] original = File.ReadAllBytes(registryPath);
        SpaceRegistryDocument core =
            SpaceRegistryCodec.Deserialize(original);
        var version3 = new SpaceRegistryV3Document(
            core,
            [],
            []);
        byte[] version3Bytes =
            SpaceRegistryV3Codec.Serialize(version3);
        SpaceMetadataPublication.Publish(
            registryPath,
            original,
            version3Bytes);

        ManagedSpaceRenamePreview preview =
            await scenario.Coordinator.PreviewRenameAsync(
                scenario.Current.SpaceId,
                scenario.Target.SpaceId,
                "Renamed Target",
                TestContext.Current.CancellationToken);
        ManagedSpaceRenameResult result =
            await scenario.Coordinator.RenameAsync(
                preview.ToRequest(),
                TestContext.Current.CancellationToken);

        Assert.True(result.Completed, result.Code);
        using JsonDocument document =
            JsonDocument.Parse(
                File.ReadAllBytes(registryPath));
        Assert.Equal(
            3,
            document.RootElement
                .GetProperty("schemaVersion")
                .GetInt32());
        Assert.Equal(
            "Renamed Target",
            ReadContext(scenario.Target)
                .Descriptor.DisplayName);
    }

    [Fact]
    public async Task Reusing_the_current_name_is_rejected_without_intent()
    {
        using Scenario scenario =
            await Scenario.CreateAsync();

        ManagedSpaceRenameException unchanged =
            await Assert.ThrowsAsync<
                ManagedSpaceRenameException>(
                async () =>
                    await scenario.Coordinator
                        .PreviewRenameAsync(
                            scenario.Current.SpaceId,
                            scenario.Target.SpaceId,
                            "Target",
                            TestContext.Current
                                .CancellationToken));

        Assert.Equal(
            "space.rename.unchanged",
            unchanged.Code);
        Assert.False(File.Exists(
            IntentPath(
                scenario.Fixture.Location,
                scenario.Target.SpaceId)));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Partial_catalog_states_recover_only_from_the_initiating_space(
        bool newDescriptor,
        bool newJournal)
    {
        using Scenario scenario =
            Scenario.CreateWithoutOpeningTarget();
        ManagedSpaceRenameIntent intent =
            scenario.CreateIntent("Renamed Target");
        string intentPath = IntentPath(
            scenario.Fixture.Location,
            scenario.Target.SpaceId);
        intent.WriteCreateNew(intentPath);
        if (newDescriptor)
        {
            SpaceMetadataPublication.Publish(
                DescriptorPath(scenario.Target),
                intent.OldDescriptorBytes,
                intent.NewDescriptorBytes);
        }
        if (newJournal)
        {
            SpaceMetadataPublication.Publish(
                JournalPath(scenario.Target),
                intent.OldJournalBytes,
                intent.NewJournalBytes);
        }
        SpaceRegistryDocument baseline =
            scenario.Fixture.ReadRegistry();
        Assert.Equal(
            intent.BaseRegistryGeneration,
            baseline.Generation);
        Assert.Equal(
            intent.BaseRegistrySha256,
            SpaceDescriptorCodec.ComputeRawSha256(
                File.ReadAllBytes(
                    Path.Combine(
                        scenario.Fixture.Location
                            .NamespaceDirectory,
                        SpaceRegistryFile
                            .RegistryFileName))));
        Assert.DoesNotContain(
            baseline.WriterSessions,
            writer => writer.Reference.ManagedSpaceId
                == scenario.Auxiliary.SpaceId);
        using IRootClaimLease auxiliaryLease =
            await scenario.Coordinator.AcquireAsync(
                Scenario.Open(scenario.Auxiliary),
                TestContext.Current.CancellationToken);
        using IRootClaimLease currentLease =
            await scenario.Coordinator.AcquireAsync(
                Scenario.Open(scenario.Current),
                TestContext.Current.CancellationToken);
        SpaceRegistryDocument before =
            scenario.Fixture.ReadRegistry();
        Assert.True(
            before.Generation
                > intent.BaseRegistryGeneration);
        WriterSessionRegistration auxiliaryWriter =
            Assert.Single(
                before.WriterSessions,
                writer => writer.Reference.ManagedSpaceId
                    == scenario.Auxiliary.SpaceId);

        SpaceCatalogSnapshot catalog =
            await scenario.Coordinator.ReadCatalogAsync(
                TestContext.Current.CancellationToken);
        SpaceCatalogEntry target =
            Assert.Single(
                catalog.Entries,
                entry => entry.SpaceId
                    == scenario.Target.SpaceId);
        Assert.Equal(
            SpaceCatalogEntryState.Unavailable,
            target.State);
        PendingManagedSpaceRename pending =
            Assert.IsType<PendingManagedSpaceRename>(
                target.PendingRename);
        Assert.Equal(
            scenario.Current.SpaceId,
            pending.InitiatingSpaceId);
        Assert.Equal(
            intent.OperationId,
            pending.OperationId);
        SpaceClaimException targetBlocked =
            await Assert.ThrowsAsync<SpaceClaimException>(
                async () =>
                    await scenario.Coordinator.AcquireAsync(
                        Scenario.Open(scenario.Target),
                        TestContext.Current
                            .CancellationToken));
        Assert.Equal(
            "space.rename.recovery_required",
            targetBlocked.Code);

        ManagedSpaceRenameException wrongHost =
            await Assert.ThrowsAsync<
                ManagedSpaceRenameException>(
                async () =>
                    await scenario.Coordinator
                        .PreviewRecoveryAsync(
                            scenario.Auxiliary.SpaceId,
                            scenario.Target.SpaceId,
                            intent.OperationId,
                            TestContext.Current
                                .CancellationToken));
        Assert.Equal(
            "space.rename.recovery_initiating_space_required",
            wrongHost.Code);

        ManagedSpaceRenameRecoveryPreview preview =
            Assert.IsType<ManagedSpaceRenameRecoveryPreview>(
                await scenario.Coordinator
                    .PreviewRecoveryAsync(
                        scenario.Current.SpaceId,
                        scenario.Target.SpaceId,
                        intent.OperationId,
                        TestContext.Current
                            .CancellationToken));
        Assert.True(preview.CanRecover);
        ManagedSpaceRenameResult result =
            await scenario.Coordinator.RecoverAsync(
                preview.ToRequest(),
                TestContext.Current.CancellationToken);
        Assert.True(result.Completed, result.Code);

        SpaceRegistryDocument after =
            scenario.Fixture.ReadRegistry();
        WriterSessionRegistration auxiliaryAfter =
            Assert.Single(
                after.WriterSessions,
                writer => writer.Reference.ManagedSpaceId
                    == scenario.Auxiliary.SpaceId);
        Assert.True(
            SpaceRegistryV3Document.SameWriter(
                auxiliaryWriter,
                auxiliaryAfter));
        Assert.Equal(
            "Renamed Target",
            ReadContext(scenario.Target)
                .Descriptor.DisplayName);
        Assert.False(File.Exists(intentPath));
    }

    [Fact]
    public async Task Completed_intent_at_old_files_is_a_replay_conflict()
    {
        using Scenario scenario =
            await Scenario.CreateAsync();
        ManagedSpaceRenameIntent completed =
            scenario.CreateIntent(
                "Renamed Target",
                ManagedSpaceRenameIntentState.Completed);
        string intentPath = IntentPath(
            scenario.Fixture.Location,
            scenario.Target.SpaceId);
        completed.WriteCreateNew(intentPath);
        byte[] descriptorBefore =
            File.ReadAllBytes(DescriptorPath(scenario.Target));
        byte[] journalBefore =
            File.ReadAllBytes(JournalPath(scenario.Target));

        ManagedSpaceRenameRecoveryPreview? preview =
            await scenario.Coordinator
                .PreviewRecoveryAsync(
                    scenario.Current.SpaceId,
                    scenario.Target.SpaceId,
                    completed.OperationId,
                    TestContext.Current
                        .CancellationToken);

        Assert.NotNull(preview);
        Assert.False(preview!.CanRecover);
        Assert.Equal(
            "space.rename.completed_replay_conflict",
            preview.StateCode);
        Assert.Equal(
            descriptorBefore,
            File.ReadAllBytes(DescriptorPath(scenario.Target)));
        Assert.Equal(
            journalBefore,
            File.ReadAllBytes(JournalPath(scenario.Target)));
        Assert.True(File.Exists(intentPath));
        ManagedSpaceRenameResult retry =
            await scenario.Coordinator.RecoverAsync(
                preview.ToRequest(),
                TestContext.Current.CancellationToken);
        Assert.False(retry.Completed);
        Assert.True(retry.RecoveryRequired);
        Assert.Equal(
            "space.rename.completed_replay_conflict",
            retry.Code);
        Assert.True(File.Exists(intentPath));
    }

    [Fact]
    public async Task Prepared_old_files_requires_exact_binding_then_explicitly_completes()
    {
        using Scenario scenario =
            await Scenario.CreateAsync();
        ManagedSpaceRenameIntent prepared =
            scenario.CreateIntent("Renamed Target");
        string intentPath = IntentPath(
            scenario.Fixture.Location,
            scenario.Target.SpaceId);
        prepared.WriteCreateNew(intentPath);
        SpaceCatalogSnapshot pendingCatalog =
            await scenario.Coordinator.ReadCatalogAsync(
                TestContext.Current.CancellationToken);
        SpaceCatalogEntry pendingEntry =
            Assert.Single(
                pendingCatalog.Entries,
                entry => entry.SpaceId
                    == scenario.Target.SpaceId);
        Assert.Equal(
            SpaceCatalogEntryState.Unavailable,
            pendingEntry.State);
        Assert.Equal(
            "space.catalog_rename_pending",
            pendingEntry.ReasonCode);
        Assert.NotNull(pendingEntry.PendingRename);
        ManagedSpaceRenameRecoveryPreview preview =
            Assert.IsType<ManagedSpaceRenameRecoveryPreview>(
                await scenario.Coordinator
                    .PreviewRecoveryAsync(
                        scenario.Current.SpaceId,
                        scenario.Target.SpaceId,
                        prepared.OperationId,
                        TestContext.Current
                            .CancellationToken));
        Assert.True(preview.CanRecover);
        Assert.Equal(
            "space.rename.recovery_confirmation_required",
            preview.StateCode);
        Assert.Equal(64, preview.IntentSha256.Length);

        ManagedSpaceRenameRecoveryRequest wrong =
            preview.ToRequest() with
            {
                ExpectedNewDescriptorSha256 =
                    new string('0', 64)
            };
        ManagedSpaceRenameException mismatch =
            await Assert.ThrowsAsync<
                ManagedSpaceRenameException>(
                async () =>
                    await scenario.Coordinator.RecoverAsync(
                        wrong,
                        TestContext.Current
                            .CancellationToken));
        Assert.Equal(
            "space.rename.recovery_identity_mismatch",
            mismatch.Code);
        Assert.Equal(
            "Target",
            ReadContext(scenario.Target)
                .Descriptor.DisplayName);
        Assert.True(File.Exists(intentPath));

        ManagedSpaceRenameResult result =
            await scenario.Coordinator.RecoverAsync(
                preview.ToRequest(),
                TestContext.Current.CancellationToken);

        Assert.True(result.Completed, result.Code);
        Assert.Equal(
            "Renamed Target",
            ReadContext(scenario.Target)
                .Descriptor.DisplayName);
        Assert.False(File.Exists(intentPath));
        Assert.Equal(
            prepared.NewJournalSha256,
            SpaceDescriptorCodec.ComputeRawSha256(
                File.ReadAllBytes(
                    JournalPath(scenario.Target))));
    }

    [Fact]
    public async Task Recovery_rejects_journal_not_derived_from_old_ready_identity()
    {
        using Scenario scenario =
            await Scenario.CreateAsync();
        ManagedSpaceRenameIntent prepared =
            scenario.CreateIntent("Renamed Target");
        ManagedSpaceRenameIntent changed =
            prepared with
            {
                NewJournalBytes =
                    prepared.OldJournalBytes.ToArray(),
                NewJournalSha256 =
                    prepared.OldJournalSha256
            };
        string intentPath = IntentPath(
            scenario.Fixture.Location,
            scenario.Target.SpaceId);
        changed.WriteCreateNew(intentPath);

        ManagedSpaceRenameRecoveryPreview preview =
            Assert.IsType<ManagedSpaceRenameRecoveryPreview>(
                await scenario.Coordinator
                    .PreviewRecoveryAsync(
                        scenario.Current.SpaceId,
                        scenario.Target.SpaceId,
                        prepared.OperationId,
                        TestContext.Current
                            .CancellationToken));

        Assert.False(preview.CanRecover);
        Assert.Equal(
            "space.rename.recovery_journal_mismatch",
            preview.StateCode);
        Assert.Equal(
            "Target",
            ReadContext(scenario.Target)
                .Descriptor.DisplayName);
        Assert.True(File.Exists(intentPath));
    }

    [Fact]
    public async Task Same_operation_id_with_replaced_intent_bytes_is_rejected()
    {
        using Scenario scenario =
            await Scenario.CreateAsync();
        ManagedSpaceRenameIntent prepared =
            scenario.CreateIntent("Renamed Target");
        string intentPath = IntentPath(
            scenario.Fixture.Location,
            scenario.Target.SpaceId);
        prepared.WriteCreateNew(intentPath);
        ManagedSpaceRenameRecoveryPreview preview =
            Assert.IsType<ManagedSpaceRenameRecoveryPreview>(
                await scenario.Coordinator
                    .PreviewRecoveryAsync(
                        scenario.Current.SpaceId,
                        scenario.Target.SpaceId,
                        prepared.OperationId,
                        TestContext.Current
                            .CancellationToken));
        ManagedSpaceRenameIntent replacement =
            (scenario.CreateIntent("Different Target")
                with
                {
                    OperationId = prepared.OperationId
                })
            .WithState(
                ManagedSpaceRenameIntentState.Prepared);
        SpaceMetadataPublication.Publish(
            intentPath,
            prepared.Serialize(),
            replacement.Serialize());

        ManagedSpaceRenameException replaced =
            await Assert.ThrowsAsync<
                ManagedSpaceRenameException>(
                async () =>
                    await scenario.Coordinator.RecoverAsync(
                        preview.ToRequest(),
                        TestContext.Current
                            .CancellationToken));

        Assert.Equal(
            "space.rename.recovery_identity_mismatch",
            replaced.Code);
        Assert.Equal(
            replacement.Serialize(),
            File.ReadAllBytes(intentPath));
        Assert.Equal(
            "Target",
            ReadContext(scenario.Target)
                .Descriptor.DisplayName);
    }

    [Fact]
    public async Task Orphan_temporary_intent_is_not_recovery_authority()
    {
        using Scenario scenario =
            await Scenario.CreateAsync();
        ManagedSpaceRenameIntent candidate =
            scenario.CreateIntent("Renamed Target");
        string directory = scenario.Fixture.Location
            .NamespaceDirectory;
        string temporary = Path.Combine(
            directory,
            ".space-rename-intent-" +
            Guid.NewGuid().ToString("N") +
            ".pending");
        File.WriteAllBytes(
            temporary,
            candidate.Serialize());

        SpaceCatalogSnapshot catalog =
            await scenario.Coordinator.ReadCatalogAsync(
                TestContext.Current.CancellationToken);
        SpaceCatalogEntry target =
            Assert.Single(
                catalog.Entries,
                entry => entry.SpaceId
                    == scenario.Target.SpaceId);
        Assert.Null(target.PendingRename);
        ManagedSpaceRenameRecoveryPreview? recovery =
            await scenario.Coordinator
                .PreviewRecoveryAsync(
                    scenario.Current.SpaceId,
                    scenario.Target.SpaceId,
                    candidate.OperationId,
                    TestContext.Current
                        .CancellationToken);
        Assert.Null(recovery);
        Assert.True(File.Exists(temporary));
    }

    [Fact]
    public async Task Completed_intent_at_three_new_files_is_cleanup_only()
    {
        using Scenario scenario =
            await Scenario.CreateAsync();
        ManagedSpaceRenameIntent prepared =
            scenario.CreateIntent("Renamed Target");
        string intentPath = IntentPath(
            scenario.Fixture.Location,
            scenario.Target.SpaceId);
        prepared.WriteCreateNew(intentPath);
        SpaceMetadataPublication.Publish(
            DescriptorPath(scenario.Target),
            prepared.OldDescriptorBytes,
            prepared.NewDescriptorBytes);
        SpaceMetadataPublication.Publish(
            JournalPath(scenario.Target),
            prepared.OldJournalBytes,
            prepared.NewJournalBytes);
        CommitRegistryRename(
            scenario,
            prepared.NewDescriptorSha256);
        prepared.PublishCompleted(intentPath);
        byte[] descriptorBefore =
            File.ReadAllBytes(DescriptorPath(scenario.Target));
        byte[] journalBefore =
            File.ReadAllBytes(JournalPath(scenario.Target));

        ManagedSpaceRenameRecoveryPreview preview =
            Assert.IsType<ManagedSpaceRenameRecoveryPreview>(
                await scenario.Coordinator
                    .PreviewRecoveryAsync(
                        scenario.Current.SpaceId,
                        scenario.Target.SpaceId,
                        prepared.OperationId,
                        TestContext.Current
                            .CancellationToken));
        Assert.True(preview.CanRecover);
        Assert.Equal(
            "space.rename.completed_cleanup_ready",
            preview.StateCode);

        ManagedSpaceRenameResult result =
            await scenario.Coordinator.RecoverAsync(
                preview.ToRequest(),
                TestContext.Current.CancellationToken);

        Assert.True(result.Completed, result.Code);
        Assert.Equal(
            descriptorBefore,
            File.ReadAllBytes(DescriptorPath(scenario.Target)));
        Assert.Equal(
            journalBefore,
            File.ReadAllBytes(JournalPath(scenario.Target)));
        Assert.False(File.Exists(intentPath));
    }

    [Fact]
    public async Task N14_consumed_recovery_requires_a_fresh_registry_bound_preview()
    {
        using Scenario scenario =
            await Scenario.CreateAsync();
        byte[] originalDescriptor =
            File.ReadAllBytes(
                DescriptorPath(scenario.Target));
        string originalDescriptorSha =
            SpaceDescriptorCodec.ComputeRawSha256(
                originalDescriptor);
        byte[] originalJournal =
            File.ReadAllBytes(
                JournalPath(scenario.Target));
        string registryPath = Path.Combine(
            scenario.Fixture.Location.NamespaceDirectory,
            SpaceRegistryFile.RegistryFileName);
        string intentPath = IntentPath(
            scenario.Fixture.Location,
            scenario.Target.SpaceId);

        ManagedSpaceRenamePreview xConfirmation =
            await scenario.Coordinator.PreviewRenameAsync(
                scenario.Current.SpaceId,
                scenario.Target.SpaceId,
                "Beta",
                TestContext.Current.CancellationToken);
        ManagedSpaceRenameIntent xPrepared =
            (scenario.CreateIntent("Beta")
                with
                {
                    OperationId =
                        xConfirmation.OperationId
                })
            .WithState(
                ManagedSpaceRenameIntentState.Prepared);
        xPrepared.WriteCreateNew(intentPath);
        byte[] xIntentBytes =
            File.ReadAllBytes(intentPath);
        ManagedSpaceRenameRecoveryPreview xRecovery =
            Assert.IsType<ManagedSpaceRenameRecoveryPreview>(
                await scenario.Coordinator
                    .PreviewRecoveryAsync(
                        scenario.Current.SpaceId,
                        scenario.Target.SpaceId,
                        xPrepared.OperationId,
                        TestContext.Current
                            .CancellationToken));
        ManagedSpaceRenameRecoveryRequest oldRecoveryRequest =
            xRecovery.ToRequest();
        ManagedSpaceRenameResult xResult =
            await scenario.Coordinator.RecoverAsync(
                oldRecoveryRequest,
                TestContext.Current.CancellationToken);
        Assert.True(xResult.Completed, xResult.Code);
        Assert.Equal(
            "Beta",
            ReadContext(scenario.Target)
                .Descriptor.DisplayName);
        Assert.False(File.Exists(intentPath));

        ManagedSpaceRenamePreview yConfirmation =
            await scenario.Coordinator.PreviewRenameAsync(
                scenario.Current.SpaceId,
                scenario.Target.SpaceId,
                "Target",
                TestContext.Current.CancellationToken);
        ManagedSpaceRenameResult yResult =
            await scenario.Coordinator.RenameAsync(
                yConfirmation.ToRequest(),
                TestContext.Current.CancellationToken);
        Assert.True(yResult.Completed, yResult.Code);
        Assert.Equal(
            originalDescriptor,
            File.ReadAllBytes(
                DescriptorPath(scenario.Target)));
        Assert.Equal(
            originalDescriptorSha,
            SpaceDescriptorCodec.ComputeRawSha256(
                File.ReadAllBytes(
                    DescriptorPath(scenario.Target))));
        Assert.Equal(
            originalJournal,
            File.ReadAllBytes(
                JournalPath(scenario.Target)));
        Assert.False(File.Exists(intentPath));

        File.WriteAllBytes(intentPath, xIntentBytes);
        byte[] registryBeforeReplay =
            File.ReadAllBytes(registryPath);
        byte[] targetDescriptorBeforeReplay =
            File.ReadAllBytes(
                DescriptorPath(scenario.Target));
        byte[] targetJournalBeforeReplay =
            File.ReadAllBytes(
                JournalPath(scenario.Target));
        byte[] controlDescriptorBeforeReplay =
            File.ReadAllBytes(
                DescriptorPath(scenario.Auxiliary));
        byte[] controlJournalBeforeReplay =
            File.ReadAllBytes(
                JournalPath(scenario.Auxiliary));

        ManagedSpaceRenameException staleRecovery =
            await Assert.ThrowsAsync<
                ManagedSpaceRenameException>(
                async () =>
                    await scenario.Coordinator
                        .RecoverAsync(
                            oldRecoveryRequest,
                            TestContext.Current
                                .CancellationToken));
        Assert.Equal(
            "space.rename.recovery_preview_stale",
            staleRecovery.Code);

        ManagedSpaceRenameException staleConfirmation =
            await Assert.ThrowsAsync<
                ManagedSpaceRenameException>(
                async () =>
                    await scenario.Coordinator
                        .RenameAsync(
                            xConfirmation.ToRequest(),
                            TestContext.Current
                                .CancellationToken));
        Assert.Equal(
            "space.rename.preview_stale",
            staleConfirmation.Code);

        Assert.Equal(
            xIntentBytes,
            File.ReadAllBytes(intentPath));
        Assert.Equal(
            registryBeforeReplay,
            File.ReadAllBytes(registryPath));
        Assert.Equal(
            targetDescriptorBeforeReplay,
            File.ReadAllBytes(
                DescriptorPath(scenario.Target)));
        Assert.Equal(
            targetJournalBeforeReplay,
            File.ReadAllBytes(
                JournalPath(scenario.Target)));
        Assert.Equal(
            controlDescriptorBeforeReplay,
            File.ReadAllBytes(
                DescriptorPath(scenario.Auxiliary)));
        Assert.Equal(
            controlJournalBeforeReplay,
            File.ReadAllBytes(
                JournalPath(scenario.Auxiliary)));

        ManagedSpaceRenameRecoveryPreview freshRecovery =
            Assert.IsType<ManagedSpaceRenameRecoveryPreview>(
                await scenario.Coordinator
                    .PreviewRecoveryAsync(
                        scenario.Current.SpaceId,
                        scenario.Target.SpaceId,
                        xPrepared.OperationId,
                        TestContext.Current
                            .CancellationToken));
        Assert.True(freshRecovery.CanRecover);
        Assert.Equal(
            oldRecoveryRequest.ExpectedIntentSha256,
            freshRecovery.IntentSha256);
        Assert.NotEqual(
            oldRecoveryRequest.ExpectedRegistryGeneration,
            freshRecovery.BaseRegistryGeneration);
        Assert.NotEqual(
            oldRecoveryRequest.ExpectedRegistrySha256,
            freshRecovery.BaseRegistrySha256);
        ManagedSpaceRenameResult explicitFreshRecovery =
            await scenario.Coordinator.RecoverAsync(
                freshRecovery.ToRequest(),
                TestContext.Current.CancellationToken);
        Assert.True(
            explicitFreshRecovery.Completed,
            explicitFreshRecovery.Code);
        Assert.Equal(
            "Beta",
            ReadContext(scenario.Target)
                .Descriptor.DisplayName);
        Assert.False(File.Exists(intentPath));
    }

    [Fact]
    public void Intent_create_new_never_overwrites_an_existing_authority()
    {
        using Scenario scenario =
            Scenario.CreateWithoutOpeningTarget();
        ManagedSpaceRenameIntent intent =
            scenario.CreateIntent("Renamed Target");
        string intentPath = IntentPath(
            scenario.Fixture.Location,
            scenario.Target.SpaceId);
        byte[] sentinel = Encoding.UTF8.GetBytes(
            "existing-authority-must-remain");
        File.WriteAllBytes(intentPath, sentinel);

        Assert.Throws<IOException>(
            () => intent.WriteCreateNew(intentPath));

        Assert.Equal(
            sentinel,
            File.ReadAllBytes(intentPath));
    }

    private static SpaceContext ReadContext(
        SpaceContext known)
    {
        byte[] descriptor = File.ReadAllBytes(
            DescriptorPath(known));
        return new SpaceContext(
            SpaceDescriptorCodec.Deserialize(descriptor),
            known.DataRoot,
            SpaceDescriptorCodec.ComputeRawSha256(
                descriptor));
    }

    private static void CommitRegistryRename(
        Scenario scenario,
        string newDescriptorSha256)
    {
        using SpaceRegistryFile.Session session =
            scenario.Fixture.Registry
                .OpenAdmissionSession(
                    TestContext.Current.CancellationToken);
        SpaceRootRegistration owner =
            session.Document.Ownerships.Single(item =>
                item.SpaceId
                    == scenario.Target.SpaceId);
        var renamed = new SpaceRootRegistration(
            owner.SpaceId,
            owner.CanonicalPath,
            owner.Identity,
            newDescriptorSha256);
        SpaceRootRegistration[] ownerships =
            session.Document.Ownerships
                .Select(item =>
                    item == owner
                        ? renamed
                        : item)
                .ToArray();
        var next = new SpaceRegistryDocument(
            session.Document.UserScope,
            checked(session.Document.Generation + 1),
            session.Document.CatalogState,
            ownerships,
            session.Document.WriterSessions);
        session.CommitRename(next, owner, renamed);
    }

    private static string DescriptorPath(
        SpaceContext context) =>
        Path.Combine(
            context.DataRoot.CanonicalPath,
            SpaceDescriptorContract.RelativeFileName);

    private static string JournalPath(
        SpaceContext context) =>
        Path.Combine(
            context.DataRoot.CanonicalPath,
            SpaceCreationIntent.FileName);

    private static string DatabasePath(
        SpaceContext context) =>
        Path.Combine(
            context.DataRoot.CanonicalPath,
            SpaceDescriptorContract.DatabaseRelativePath
                .Replace(
                    '/',
                    Path.DirectorySeparatorChar));

    private static string IntentPath(
        SpaceRegistryLocation location,
        SpaceId targetSpaceId) =>
        ManagedSpaceRenameIntent.PathFor(
            location.NamespaceDirectory,
            targetSpaceId);

    private sealed class Scenario : IDisposable
    {
        private Scenario(
            Fixture fixture,
            JsonRootClaimCoordinator coordinator,
            SpaceContext current,
            SpaceContext target,
            SpaceContext auxiliary,
            IRootClaimLease currentLease,
            IRootClaimLease? auxiliaryLease)
        {
            Fixture = fixture;
            Coordinator = coordinator;
            Current = current;
            Target = target;
            Auxiliary = auxiliary;
            CurrentLease = currentLease;
            AuxiliaryLease = auxiliaryLease;
        }

        public Fixture Fixture { get; }
        public JsonRootClaimCoordinator Coordinator { get; }
        public SpaceContext Current { get; }
        public SpaceContext Target { get; }
        public SpaceContext Auxiliary { get; }
        public IRootClaimLease CurrentLease { get; }
        public IRootClaimLease? AuxiliaryLease { get; }

        public static async Task<Scenario> CreateAsync()
        {
            Scenario scenario =
                CreateWithoutOpeningTarget();
            IRootClaimLease currentLease =
                await scenario.Coordinator.AcquireAsync(
                    new RootClaimRequest(
                        scenario.Current,
                        RootClaimOperation.OpenExistingSpace,
                        RootWriterBoundary
                            .CooperatingManagedWritersOnly,
                        []),
                    TestContext.Current.CancellationToken);
            return new Scenario(
                scenario.Fixture,
                scenario.Coordinator,
                scenario.Current,
                scenario.Target,
                scenario.Auxiliary,
                currentLease,
                auxiliaryLease: null);
        }

        public static async Task<Scenario>
            CreateWithAuxiliaryWriterAsync()
        {
            Scenario scenario =
                CreateWithoutOpeningTarget();
            IRootClaimLease auxiliaryLease =
                await scenario.Coordinator.AcquireAsync(
                    Open(scenario.Auxiliary),
                    TestContext.Current.CancellationToken);
            try
            {
                IRootClaimLease currentLease =
                    await scenario.Coordinator.AcquireAsync(
                        Open(scenario.Current),
                        TestContext.Current
                            .CancellationToken);
                return new Scenario(
                    scenario.Fixture,
                    scenario.Coordinator,
                    scenario.Current,
                    scenario.Target,
                    scenario.Auxiliary,
                    currentLease,
                    auxiliaryLease);
            }
            catch
            {
                auxiliaryLease.Dispose();
                throw;
            }
        }

        public static Scenario CreateWithoutOpeningTarget()
        {
            Fixture fixture = Fixture.Create();
            JsonRootClaimCoordinator coordinator =
                fixture.Coordinator();
            SpaceContext current =
                CreateReadySpace(
                    coordinator,
                    fixture,
                    "Alpha",
                    "11111111-1111-4111-8111-111111111111",
                    "alpha",
                    bootstrap: true);
            SpaceContext target =
                CreateReadySpace(
                    coordinator,
                    fixture,
                    "Target",
                    "22222222-2222-4222-8222-222222222222",
                    "target",
                    bootstrap: false);
            SpaceContext auxiliary =
                CreateReadySpace(
                    coordinator,
                    fixture,
                    "Auxiliary",
                    "33333333-3333-4333-8333-333333333333",
                    "auxiliary",
                    bootstrap: false);
            return new Scenario(
                fixture,
                coordinator,
                current,
                target,
                auxiliary,
                new NoopLease(),
                auxiliaryLease: null);
        }

        public ManagedSpaceRenameIntent CreateIntent(
            string newName,
            ManagedSpaceRenameIntentState state =
                ManagedSpaceRenameIntentState.Prepared)
        {
            byte[] oldDescriptor =
                File.ReadAllBytes(
                    DescriptorPath(Target));
            string oldDigest =
                SpaceDescriptorCodec.ComputeRawSha256(
                    oldDescriptor);
            byte[] oldJournal =
                File.ReadAllBytes(JournalPath(Target));
            RootClaimLeaseReference initializer =
                SpaceCreationIntent.ReadReadyReference(
                    Target.DataRoot.Identity,
                    Target.SpaceId,
                    oldDigest,
                    oldJournal);
            byte[] newDescriptor =
                SpaceDescriptorCodec.Serialize(
                    new SpaceDescriptor(
                        Target.SpaceId,
                        newName));
            string newDigest =
                SpaceDescriptorCodec.ComputeRawSha256(
                    newDescriptor);
            byte[] newJournal =
                SpaceCreationIntent.CreateReadyBytes(
                    initializer,
                    newDigest);
            using SpaceRegistryFile.Session session =
                Fixture.Registry.OpenAdmissionSession(
                    TestContext.Current.CancellationToken);
            return ManagedSpaceRenameIntent.Create(
                Guid.NewGuid(),
                Current.SpaceId,
                Target.SpaceId,
                Target.DataRoot.CanonicalPath,
                Target.DataRoot.Identity,
                Target.Descriptor.DisplayName,
                newName,
                oldDescriptor,
                newDescriptor,
                oldJournal,
                newJournal,
                session.Document.Generation,
                session.RegistryRawSha256)
                .WithState(state);
        }

        public void Dispose()
        {
            CurrentLease.Dispose();
            AuxiliaryLease?.Dispose();
        }

        public static RootClaimRequest Open(
            SpaceContext context) =>
            new(
                context,
                RootClaimOperation.OpenExistingSpace,
                RootWriterBoundary
                    .CooperatingManagedWritersOnly,
                []);

        private static SpaceContext CreateReadySpace(
            JsonRootClaimCoordinator coordinator,
            Fixture fixture,
            string displayName,
            string templateId,
            string leaf,
            bool bootstrap)
        {
            SpaceContext context;
            using (IRootClaimLease lease =
                (bootstrap
                    ? coordinator
                        .BootstrapAndCreateManagedAsync(
                            new SpaceDescriptor(
                                SpaceId.Parse(templateId),
                                displayName),
                            fixture.Parent,
                            leaf,
                            RootWriterBoundary
                                .CooperatingManagedWritersOnly,
                            TestContext.Current
                                .CancellationToken)
                    : coordinator
                        .CreateManagedAsync(
                            new SpaceDescriptor(
                                SpaceId.Parse(templateId),
                                displayName),
                            fixture.Parent,
                            leaf,
                            RootWriterBoundary
                                .CooperatingManagedWritersOnly,
                            TestContext.Current
                                .CancellationToken))
                    .GetAwaiter()
                    .GetResult())
            {
                context = lease.Context;
                string database =
                    DatabasePath(context);
                Directory.CreateDirectory(
                    Path.GetDirectoryName(database)!);
                File.WriteAllBytes(
                    database,
                    SHA256.HashData(
                        Encoding.UTF8.GetBytes(
                            context.SpaceId.ToString())));
                coordinator.CompleteInitializationAsync(
                    lease,
                    TestContext.Current.CancellationToken)
                    .AsTask()
                    .GetAwaiter()
                    .GetResult();
            }
            return context;
        }
    }

    private sealed record Fixture(
        string Parent,
        SpaceRegistryLocation Location,
        SpaceRegistryFile Registry)
    {
        public static Fixture Create()
        {
            if (!OperatingSystem.IsWindows())
            {
                throw new PlatformNotSupportedException(
                    "test.windows_native_required");
            }
            string parent = Path.Combine(
                Path.GetTempPath(),
                "w1-rename-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(parent);
            using WindowsIdentity user =
                WindowsIdentity.GetCurrent();
            string sid = user.User?.Value
                ?? throw new InvalidOperationException(
                    "test.windows_user_scope_required");
            var location = new SpaceRegistryLocation(
                Path.Combine(
                    parent,
                    "registry-" + Guid.NewGuid().ToString("N")),
                sid);
            return new Fixture(
                parent,
                location,
                new SpaceRegistryFile(
                    location,
                    new Win32RootIdentityResolver()));
        }

        public JsonRootClaimCoordinator Coordinator() =>
            new(
                Location,
                new Win32RootIdentityResolver(),
                Guid.NewGuid());

        public SpaceRegistryDocument ReadRegistry()
        {
            byte[] bytes = File.ReadAllBytes(
                Path.Combine(
                    Location.NamespaceDirectory,
                    SpaceRegistryFile.RegistryFileName));
            using var document =
                System.Text.Json.JsonDocument.Parse(bytes);
            return document.RootElement
                .TryGetProperty(
                    "schemaVersion",
                    out System.Text.Json.JsonElement version)
                && version.TryGetInt32(out int schema)
                && schema == 3
                    ? SpaceRegistryV3Codec.Deserialize(bytes)
                        .Registry
                    : SpaceRegistryCodec.Deserialize(bytes);
        }
    }

    private sealed class NoopLease : IRootClaimLease
    {
        public SpaceContext Context =>
            throw new NotSupportedException();

        public RootClaimLeaseReference Reference =>
            throw new NotSupportedException();

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() =>
            ValueTask.CompletedTask;
    }
}
