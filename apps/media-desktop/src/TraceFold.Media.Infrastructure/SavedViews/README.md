# Saved-view persistence

`EfSavedViewStore` persists `ISavedViewStore` against the exact current-Host
`IDbContextFactory<MediaDesktopDbContext>`. It accepts no SpaceId, database path
or global current-space lookup. Construction opens no database and starts no
worker.

`saved_views` stores a stable view ID, name, positive row-CAS revision,
definition-schema version and the exact JSON text. The row revision is
independent of the definition-schema version. Create writes revision 1;
definition update and rename increment it exactly once under an
`id + expected version` predicate; delete uses the same predicate. Missing and
version-conflict outcomes remain distinct.

Reads establish a SQLite transaction snapshot and check the stored definition's
UTF-8 byte length with SQL before materializing payload text. A corrupted row
over the 16 KiB definition budget fails the store read rather than being
truncated, omitted or returned as an empty list. Persisted payload bytes are
decoded as strict UTF-8. Writes enforce the same byte budget before SQLite and
reject invalid names before persistence.

The table contains no roots or paths to rebase. A database backup/copy retains
the view ID, row revision, definition-schema version and exact definition JSON;
same-Space D2 relocation must leave them unchanged. A source and target Host
that contain the same view ID remain separate databases, and the store resolves
only through the factory supplied to that Host.

`EfSavedViewStoreTests` defines isolated SQLite coverage for migration over
existing data, CRUD/CAS, unknown/raw definitions, duplicate IDs across Hosts,
the write/read byte budget, D1 consistent capture plus restore sanitization,
and D2 snapshot/path-rebind retention. `SavedViewRegistrationTests` checks that
the production Application service resolves from the current-Host store without
creating a host. The service registration and these definitions have not been
run as a unit; test source is not runtime evidence until bound to a recorded
execution.
