using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Paths;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed partial class JsonRootClaimCoordinator
{
    public async ValueTask<ILegacyStartupSession> BeginLegacyStartupAsync(string requestedDataRoot, CancellationToken token)
    {
        _ = LegacyPaths([requestedDataRoot]);
        token.ThrowIfCancellationRequested();
        var missing = new List<string>();
        var probes = new List<IRootIdentityHandle>();
        LegacySession? session = null;
        string stage = "startup_anchor";
        SpacesFailurePhase phase = SpacesFailurePhase.StartupAnchor;
        Exception? primary = null;
        try
        {
            string current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(requestedDataRoot));
            RootIdentitySnapshot? existing = null;
            for (int depth = 0; existing is null; depth++)
            {
                token.ThrowIfCancellationRequested();
                if (depth >= 128) throw new SpaceClaimException("writer.startup_parent_limit");
                try { existing = Resolve(current, probes); }
                catch (SpaceClaimException exception) when (exception.Code == "space.requested_directory_not_found")
                {
                    string name = Path.GetFileName(current);
                    string? parent = Path.GetDirectoryName(current);
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(parent))
                        throw new SpaceClaimException("writer.startup_parent_unknown");
                    OwnedSpaceDirectory.RequireLeaf(name);
                    missing.Add(name);
                    current = parent;
                }
            }
            if (existing.AncestorIdentities.Count == 0)
                throw new SpaceClaimException("writer.startup_ancestor_too_broad");
            RootIdentitySnapshot dataRoot;
            stage = "startup_admission";
            phase = SpacesFailurePhase.StartupAdmission;
            if (missing.Count == 0)
            {
                session = (LegacySession)await BeginLegacyAsync([existing.CanonicalPath], token).ConfigureAwait(false);
                dataRoot = existing;
            }
            else
            {
                missing.Reverse();
                session = (LegacySession)await BeginLegacyCreatingAsync(existing.CanonicalPath, missing[0], token).ConfigureAwait(false);
                dataRoot = session.UsedRootUnion[0].Anchor;
                for (int i = 1; i < missing.Count; i++)
                {
                    IRootIdentityHandle created = CreateContainedLegacyRoot(session, dataRoot.CanonicalPath, missing[i], token);
                    session.Guards.Add(created);
                    dataRoot = created.Snapshot;
                }
                ReserveLegacy(session, [dataRoot.CanonicalPath], token);
            }
            MoveLegacyStartupRootFirst(session, dataRoot, token);
            stage = "startup_roles";
            phase = SpacesFailurePhase.StartupRoles;
            // Reuse the existing authoritative legacy path provider with an
            // explicit native canonical root; no profile/env fallback or new layout.
            AppDataPaths paths = new LocalAppDataPathProvider(dataRoot.CanonicalPath).GetPaths();
            string logs = EnsureLegacyStartupRole(session, dataRoot, Path.GetFileName(paths.LogsDirectory), token);
            string work = EnsureLegacyStartupRole(session, dataRoot, Path.GetFileName(paths.DefaultWorkDirectory), token);
            try
            {
                FileAttributes attributes = File.GetAttributes(paths.DatabasePath);
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw new SpaceClaimException("writer.startup_database_not_regular");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            if (Resolve(dataRoot.CanonicalPath, session.Guards).Identity != dataRoot.Identity)
                throw new SpaceClaimException("writer.startup_data_root_changed");
            session.SetStartupPaths(paths with { LogsDirectory = logs, DefaultWorkDirectory = work });
        }
        catch (Exception exception) { primary = exception; }
        var cleanup = new List<Exception>();
        foreach (IRootIdentityHandle probe in probes) DisposeCreationResource(probe, cleanup);
        if (primary is not null || cleanup.Count != 0)
        {
            if (session is not null) DisposeCreationResource(session, cleanup); // uncertain, never normal-release partial startup
            SpacesFailureFacts facts = CaptureSpacesFailure(primary, cleanup, phase, "writer.legacy_startup_failed");
            try { ThrowOwnedOperationFailures(primary, cleanup, "writer.legacy_startup_failed", phase); }
            catch (OperationCanceledException) { throw; }
            catch (Exception exception)
            {
                throw new LegacyStartupException(facts.PrimaryStableCode ?? "writer.startup_unavailable",
                    stage, session?.Reference, exception, facts);
            }
        }
        return session ?? throw new SpaceClaimException("writer.startup_session_missing");
    }

    private string EnsureLegacyStartupRole(LegacySession own, RootIdentitySnapshot root, string leaf, CancellationToken token)
    {
        IRootIdentityHandle? existing = null;
        try { existing = _resolver.Resolve(Path.Combine(root.CanonicalPath, leaf)); }
        catch (SpaceClaimException exception) when (exception.Code == "space.requested_directory_not_found") { }
        if (existing is null)
        {
            IRootIdentityHandle created = CreateContainedLegacyRoot(own, root.CanonicalPath, leaf, token);
            own.Guards.Add(created);
            return created.Snapshot.CanonicalPath;
        }
        own.Guards.Add(existing);
        ReserveLegacy(own, [existing.Snapshot.CanonicalPath], token);
        return existing.Snapshot.CanonicalPath;
    }

    private void MoveLegacyStartupRootFirst(LegacySession own, RootIdentitySnapshot dataRoot, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        SpaceRegistryFile.Session? locked = null;
        Exception? primary = null;
        try
        {
            locked = _registry.OpenAdmissionSession(token);
            WriterSessionRegistration old = RequireLegacyRecord(locked, own);
            if (old.Roots[0].AnchorIdentity != dataRoot.Identity)
            {
                WriterRootRegistration first = old.Roots.Single(r => !r.IsProspective && r.AnchorIdentity == dataRoot.Identity);
                WriterRootRegistration[] reordered = new[] { first }.Concat(old.Roots.Where(r => !ReferenceEquals(r, first))).ToArray();
                var nextRecord = new WriterSessionRegistration(old.Reference, old.State, old.Phase, checked(old.Revision + 1), 2, reordered);
                var next = locked.Document.WithWriterSessions(locked.Document.WriterSessions.Select(r => r.Reference == own.Reference ? nextRecord : r));
                locked.Commit(next);
                own.Update(nextRecord.Revision, new[] { WriterRootReservation.Existing(dataRoot) }.Concat(
                    own.UsedRootUnion.Where(r => r.Anchor.Identity != dataRoot.Identity)).ToArray(), []);
            }
        }
        catch (Exception exception) { primary = exception; }
        var cleanup = new List<Exception>();
        if (locked is not null) DisposeCreationResource(locked, cleanup);
        ThrowOwnedOperationFailures(primary, cleanup, "writer.startup_root_order_cleanup_failed", SpacesFailurePhase.StartupAdmission);
    }
}
