using TraceFold.Media.Desktop.Diagnostics;
using TraceFold.Media.Desktop.Lifecycle;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Lifecycle;

public sealed class DesktopCommandLineRoutingTests
{
    private const string ProductRoot =
        "apps/media-desktop/src/TraceFold.Media.Desktop";

    [Theory]
    [InlineData("--package-probe-root")]
    [InlineData("--package-probe-token")]
    [InlineData("--package-probe-scenario")]
    [InlineData("--stage4-package-probe-root")]
    [InlineData("--stage4-package-probe-token")]
    [InlineData("--stage4-package-probe-mode")]
    [InlineData("--stage4-package-probe-fault")]
    public void Package_probe_arguments_are_reserved_before_managed_parsing(
        string argument)
    {
        Assert.True(PackageProbeOptions.IsRequested([argument]));
        Assert.False(PackageProbeOptions.IsRequested([]));
        Assert.False(PackageProbeOptions.IsRequested(
            ["--managed-space-id", "11111111-2222-3333-4444-555555555555"]));
    }

    [Fact]
    public void Managed_arguments_are_not_mistaken_for_probe_arguments()
    {
        DesktopLaunchOptionResult result = DesktopLaunchOptionParser.Parse(
            ["--managed-space-id", "11111111-2222-3333-4444-555555555555"]);

        Assert.Equal(DesktopLaunchOptionState.Ready, result.State);
        Assert.True(result.Options!.IsManaged);
    }

    [Fact]
    public void Mixed_probe_and_managed_arguments_fail_without_fallback()
    {
        string[] arguments =
        [
            "--managed-space-id",
            "11111111-2222-3333-4444-555555555555",
            "--package-probe-root",
            @"T:\owned-probe"
        ];

        Assert.True(PackageProbeOptions.IsRequested(arguments));
        PackageProbeOptionResult result = PackageProbeOptions.Parse(arguments);
        Assert.Equal(PackageProbeOptionState.Invalid, result.State);
        Assert.Null(result.Request);
    }

    [Fact]
    public void Program_orders_probe_resolve_app_instance_acquire_and_preferences()
    {
        string program = File.ReadAllText(
            FindFile(Path.Combine(ProductRoot, "Program.cs")));

        AssertInOrder(
            program,
            "PackageProbeOptions.IsRequested(args)",
            "DesktopLaunchOptionParser.Parse(args)",
            "OwnedValidationMarkerCodec.DecodeAndVerify(",
            "OwnedValidationSpaceServicesFactory",
            ".CreateExplicitForRecoveryAsync(",
            "routeOptions.BindOwnedValidation(",
            "CurrentUserSpaceServicesFactory.CreateProduction()",
            "DesktopManagedSpaceMigrationRecoveryDiscovery",
            "if (options.IsManaged && !recoveryStartup)",
            "ManagedSpaceLaunchResolver.ResolveAsync(",
            "AppInstance.GetCurrent()",
            "AppInstance.FindOrRegisterForKey(",
            "if (!primary.IsCurrent)",
            "AcquireResolvedPrimaryAsync(",
            "Microsoft.UI.Xaml.Application.Start(");
        Assert.Contains(
            "OwnedValidationMarkerCodec.TokenEnvironmentVariable",
            program,
            StringComparison.Ordinal);
        Assert.Contains(
            "if (ownedValidationLaunch is null)",
            program,
            StringComparison.Ordinal);
        Assert.Matches(
            @"AppInstance\.FindOrRegisterForKey\(\s*"
            + @"recoveryStartup\s*"
            + @"\?\s*ownedValidationLaunch\s*"
            + @"is\s*\{\s*Mode:\s*OwnedValidationLaunchMode\.Managed\s*\}\s*"
            + @"ownedInstanceRecovery\s*"
            + @"\? DesktopInstanceKeyPolicy\.ForOwnedRecovery\(\s*"
            + @"options,\s*ownedInstanceRecovery\.ScopeId,\s*"
            + @"ownedInstanceRecovery\.NamespaceName\)\s*"
            + @": DesktopInstanceKeyPolicy\.RecoveryKey\s*"
            + @": DesktopInstanceKeyPolicy\.For\(options\)\);",
            program);
        Assert.DoesNotContain(
            "FindOrRegisterForKey(\"TraceFold.MediaDesktop\")",
            program);
        Assert.Matches(
            @"managedLaunch\s*=\s*ManagedSpaceLaunchSession\s*"
            + @"\.AcquireResolvedPrimaryAsync\(",
            program);
        Assert.Matches(
            @"uiPreferences\s*=\s*UiPreferencesStartup\.Load\(\s*"
            + @"managedLaunch\.Paths\);",
            program);
        Assert.Matches(
            @"AppDataPaths legacyPaths\s*=\s*"
            + @"LegacyStartupPathContract\.RequireAdmittedStartupPaths\("
            + @"[\s\S]*?admissionPhase\s*=\s*"
            + @"DesktopLifecyclePhases\.Preferences;\s*"
            + @"uiPreferences\s*=\s*UiPreferencesStartup\.Load\(legacyPaths\);",
            program);
        Assert.Contains("appOwnsLaunchAdmissions = true;", program);
        Assert.Contains("if (!appOwnsLaunchAdmissions)", program);
        Assert.Contains("ReleaseBeforeAppStart(", program);
        AssertInOrder(
            program,
            "if (!primary.IsCurrent)",
            "if (spaceCoordinator is null)",
            "if (ownedValidationLaunch is not null)",
            "legacyStartupSession = spaceCoordinator",
            ".BeginLegacyStartupAsync(",
            "LegacyStartupPathContract.RequireAdmittedStartupPaths(",
            "uiPreferences = UiPreferencesStartup.Load(legacyPaths)",
            "Microsoft.UI.Xaml.Application.Start(");
        Assert.Matches(
            @"if \(spaceCoordinator is null\)[\s\S]*?"
            + @"if \(ownedValidationLaunch is not null\)[\s\S]*?"
            + @"spaceCoordinator =\s*"
            + @"CurrentUserSpaceServicesFactory\.CreateProduction\(\);",
            program);
        Assert.Matches(
            @"new App\(\s*primary,\s*uiPreferences,\s*spaceCoordinator,"
            + @"\s*managedLaunch,\s*legacyStartupSession,\s*lifecycleOutcome,"
            + @"\s*ownedValidationLaunch,\s*"
            + @"recoveryStartup \? recoveryCandidates : null\);",
            program);
        Assert.Contains(
            "DesktopManagedSpaceMigrationRecoveryDiscovery",
            program,
            StringComparison.Ordinal);
        Assert.Contains(
            "if (options.IsManaged && !recoveryStartup)",
            program,
            StringComparison.Ordinal);
        Assert.Contains(
            "if (recoveryStartup)",
            program,
            StringComparison.Ordinal);
        Assert.Contains(
            "DesktopInstanceKeyPolicy.RecoveryKey",
            program,
            StringComparison.Ordinal);
        AssertInOrder(
            program,
            "DesktopManagedSpaceMigrationRecoveryDiscovery",
            "AppInstance.FindOrRegisterForKey(",
            "if (recoveryStartup)",
            ".AcquireResolvedPrimaryAsync(");
        Assert.Matches(
            @"redirectExitCode != 0\s*"
            + @"\? redirectExitCode\s*"
            + @": redirectLifecycle\.ExitCode",
            program);
        Assert.Contains(
            "legacyStartupSession.DisposeAsync()",
            program,
            StringComparison.Ordinal);
        Assert.Contains(
            ".BeginLegacyStartupAsync(",
            program,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "Directory.Exists",
            program,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "BeginLegacyCreatingAsync",
            program,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "CreateContainedRootAsync",
            program,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "new JsonRootClaimCoordinator",
            program,
            StringComparison.Ordinal);
        Assert.Contains(
            "var lifecycleOutcome = new DesktopLifecycleOutcome();",
            program,
            StringComparison.Ordinal);
        Assert.Contains(
            "DesktopLifecycleDiagnostics.Present(",
            program,
            StringComparison.Ordinal);
        AssertInOrder(
            program,
            "DesktopLifecycleDiagnostics.Present(",
            "return lifecycle.ExitCode;");

        string app = File.ReadAllText(
            FindFile(Path.Combine(ProductRoot, "App.xaml.cs")));
        AssertInOrder(
            app,
            "DesktopCompositionRoot.BuildManagedHost(",
            "IDirectorySettingsStore>()",
            ".LoadAsync(CancellationToken.None)",
            "await _host.StartAsync()",
            "AttachHostOperations(",
            "window.AppWindow.Closing += OnMainWindowClosing;",
            "window.Activate();");
        AssertInOrder(
            app,
            "private AppShutdownCoordinator CreateShutdownCoordinator(IHost host)",
            "new AppShutdownCoordinator(",
            "host.Services.GetRequiredService<IUiWriteGate>()",
            "IMediaOperationDrainObserver>()",
            "softwareLaunchAdmission: host.Services.GetRequiredService<",
            "ISoftwareLaunchAdmissionGate>(),",
            "softwareLaunchService: host.Services.GetService<",
            "ISoftwareLaunchService>());");
        AssertInOrder(
            app,
            "_migrationRoot = new DesktopManagedSpaceMigrationRoot(",
            "migrationLaunchRelease.ReleaseAsync);");
        AssertInOrder(
            app,
            "_shutdownCoordinator = CreateShutdownCoordinator(_host);",
            "migrationLaunchRelease?.Attach(_shutdownCoordinator);");
        AssertInOrder(
            app,
            "var targetLaunchRelease = new DesktopLaunchMaintenanceRelease();",
            "targetLaunchRelease.ReleaseAsync);",
            "targetLaunchRelease.Attach(targetShutdown);");
        AssertInOrder(
            app,
            "_shutdownCoordinator.StopAsync",
            "if (writersStopped)",
            "ReleaseLaunchAdmissionAsync",
            "AppInstance.GetCurrent().UnregisterKey()");
        Assert.Contains(
            "CanCompleteWithoutShutdownCoordinator(",
            app,
            StringComparison.Ordinal);
        Assert.Contains(
            "\"desktop.startup_abort_unconfirmed\"",
            app,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "_host?.Dispose();",
            app,
            StringComparison.Ordinal);
        AssertInOrder(
            app,
            "private async Task<bool> ReleaseLaunchAdmissionAsync()",
            "CompleteDrainAsync",
            "_legacyStartupSession.DisposeAsync()",
            "_managedSpaceLaunch.DisposeAsync()");
        AssertInOrder(
            app,
            "DesktopCompositionRoot.BuildManagedHost(",
            "_legacyStartupSession is not null",
            "DesktopCompositionRoot.BuildHost(");
        Assert.Contains(
            "writersStopped = await _shutdownCoordinator",
            app,
            StringComparison.Ordinal);
        Assert.Contains(
            "DesktopLaunchFailed ErrorCode={ErrorCode}",
            app,
            StringComparison.Ordinal);
        Assert.Contains(
            "_lifecycleOutcome.MarkTerminal()",
            app,
            StringComparison.Ordinal);
        Assert.Contains(
            "window.AppWindow.Closing += OnMainWindowClosing;",
            app,
            StringComparison.Ordinal);
        AssertInOrder(
            app,
            "args.Cancel = true;",
            "_ = ShutdownAndExitAsync();",
            "if (!fullyStopped)",
            "Volatile.Write(ref _windowCloseAfterShutdown, 1);",
            "Exit();");
        Assert.Contains(
            "DesktopLifecyclePhases.LegacyDrain",
            app,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "Log.Error(exception, \"LegacyWriterDrainFailed\")",
            app,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "Log.Error(exception, \"LegacyWriterReleaseFailed\")",
            app,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "Log.Error(exception, \"ManagedSpaceReleaseFailed\")",
            app,
            StringComparison.Ordinal);

        string lifecycle = File.ReadAllText(
            FindFile(Path.Combine(
                ProductRoot,
                "Lifecycle",
                "DesktopLifecycleOutcome.cs")));
        Assert.Contains(
            "ManagedDirectorySettingsException settings => settings.Code",
            lifecycle,
            StringComparison.Ordinal);
        Assert.Contains(
            "public DesktopLifecycleFailure? Primary =>",
            lifecycle,
            StringComparison.Ordinal);
        Assert.Contains(
            "public DesktopLifecycleFailure? CleanupFailure =>",
            lifecycle,
            StringComparison.Ordinal);
        Assert.Contains(
            "SpacesFailureFacts.TryRead(",
            lifecycle,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "exception.Message",
            lifecycle,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            ".Flatten(",
            lifecycle,
            StringComparison.Ordinal);

        string session = File.ReadAllText(
            FindFile(Path.Combine(
                ProductRoot,
                "Lifecycle",
                "ManagedSpaceLaunchSession.cs")));
        Assert.DoesNotContain(
            "PreparePrimaryAsync",
            session,
            StringComparison.Ordinal);

        string composition = File.ReadAllText(
            FindFile(Path.Combine(
                ProductRoot,
                "Composition",
                "DesktopCompositionRoot.cs")));
        Assert.Contains(
            "services.AddMediaManagedSpaceInfrastructure(",
            composition,
            StringComparison.Ordinal);
        Assert.Contains(
            "services.AddMediaInfrastructureWithPaths(paths);",
            composition,
            StringComparison.Ordinal);
        Assert.Contains(
            "services.AddSingleton<IUiWriteGate, UiWriteGate>();",
            composition,
            StringComparison.Ordinal);
        Assert.Contains(
            "services.AddSingleton(managedLease);",
            composition,
            StringComparison.Ordinal);
        Assert.Contains(
            "services.AddSingleton(operations);",
            composition,
            StringComparison.Ordinal);
        Assert.Contains(
            "managedLease is not IManagedSpaceOperations operations",
            composition,
            StringComparison.Ordinal);
        Assert.Contains(
            "services.AddSingleton(legacyWriterSession);",
            composition,
            StringComparison.Ordinal);
        Assert.Contains(
            "services.AddSingleton<IRootIdentityProbe>(",
            composition,
            StringComparison.Ordinal);
        Assert.Contains(
            "ownedValidationLaunch.IdentityProbe",
            composition,
            StringComparison.Ordinal);
        Assert.Contains(
            "services.AddSingleton<IOwnedValidationChildMarkerSource>(",
            composition,
            StringComparison.Ordinal);
        string protection = File.ReadAllText(
            FindFile(Path.Combine(
                ProductRoot,
                "Services",
                "DataProtectionDesktopServices.cs")));
        Assert.Matches(
            @"new UserDataRestoreNewSpacePreparer\(\s*"
            + @"spaceCoordinator\.Value,\s*"
            + @"rootIdentityProbe: rootIdentityProbe\)",
            protection);
        Assert.DoesNotContain(
            "new Win32RootIdentityResolver",
            protection,
            StringComparison.Ordinal);
        string spaces = File.ReadAllText(
            FindFile(Path.Combine(
                ProductRoot,
                "Services",
                "DataSpacesDesktopServices.cs")));
        Assert.Matches(
            @"new ManagedSpaceCreationService\(\s*"
            + @"_coordinator\.Value,\s*"
            + @"rootIdentityProbe\)",
            spaces);
        Assert.Contains(
            "provider.GetRequiredService<IRootIdentityProbe>()",
            composition,
            StringComparison.Ordinal);
        Assert.Contains(
            "services.AddSingleton(registeredCoordinator);",
            composition,
            StringComparison.Ordinal);
        Assert.Contains(
            "() => registeredCoordinator",
            composition,
            StringComparison.Ordinal);
        Assert.Contains(
            "services.AddSingleton<IManagedSpaceOpener>",
            composition,
            StringComparison.Ordinal);
        Assert.Contains(
            "services.AddSingleton<IManagedSpaceCreator>",
            composition,
            StringComparison.Ordinal);
        Assert.Contains(
            "services.AddSingleton<ILegacyWriterAdmission>",
            composition,
            StringComparison.Ordinal);
        Assert.Contains(
            "services.AddSingleton<IRootClaimCoordinator>",
            composition,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "RemoveAll<IMediaOperationCoordinator>",
            composition,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Owned_observer_requires_settings_reinitialization_ready()
    {
        string observer = File.ReadAllText(FindFile(
            Path.Combine(
                ProductRoot,
                "Lifecycle",
                "RecoveredTargetReadyObserver.cs")));

        AssertInOrder(
            observer,
            "await settings.SaveCommand.ExecuteAsync(null);",
            "if (settings.Errors.Count != 0)",
            "startupCoordinator.Current.State != StartupState.Ready",
            "desktop.owned_validation_settings_reinitialize_failed",
            "IDirectorySettingsStore store =",
            "ISavedViewStore savedViewStore =",
            "await savedViews.SaveCurrentCommand.ExecuteAsync(null);");
    }

    private static void AssertInOrder(string source, params string[] markers)
    {
        int previous = -1;
        foreach (string marker in markers)
        {
            int index = source.IndexOf(marker, StringComparison.Ordinal);
            Assert.True(index > previous, $"Expected '{marker}' after prior marker.");
            previous = index;
        }
    }

    private static string FindFile(string relativePath)
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            string path = Path.Combine(
                current.FullName,
                relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(path))
            {
                return path;
            }

            current = current.Parent;
        }

        throw new FileNotFoundException(
            "Repository file is missing: " + relativePath);
    }
}
