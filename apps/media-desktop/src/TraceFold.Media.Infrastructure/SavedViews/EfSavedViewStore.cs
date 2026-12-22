using System.Data.Common;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.SavedViews;
using TraceFold.Media.Infrastructure.Persistence;

namespace TraceFold.Media.Infrastructure.SavedViews;

public sealed class EfSavedViewStore(
    IDbContextFactory<MediaDesktopDbContext> contextFactory)
    : ISavedViewStore
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly IDbContextFactory<MediaDesktopDbContext>
        _contextFactory = contextFactory
        ?? throw new ArgumentNullException(nameof(contextFactory));

    public async Task<IReadOnlyList<SavedLibraryView>> ListAsync(
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await _contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction =
            await context.Database.BeginTransactionAsync(
                cancellationToken);
        await RequirePayloadBudgetAsync(
            context,
            id: null,
            cancellationToken);
        var rows = new List<SavedLibraryView>();
        await using DbCommand command = CreateCommand(
            context,
            """
            SELECT id,
                   name,
                   version,
                   definition_version,
                   CAST(definition_json AS BLOB)
            FROM saved_views
            ORDER BY name, id
            """);
        await using DbDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(ReadRow(reader));
        }

        await reader.DisposeAsync();
        await transaction.CommitAsync(cancellationToken);
        return Array.AsReadOnly(rows.ToArray());
    }

    public async Task<SavedLibraryView?> FindAsync(
        Guid id,
        CancellationToken cancellationToken)
    {
        if (id == Guid.Empty)
        {
            throw InvalidIdentity();
        }
        await using MediaDesktopDbContext context =
            await _contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction =
            await context.Database.BeginTransactionAsync(
                cancellationToken);
        SavedLibraryView? row =
            await ReadBoundedRowAsync(
                context,
                id,
                cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return row;
    }

    public async Task<SavedLibraryView> CreateAsync(
        string name,
        int definitionVersion,
        string definitionJson,
        CancellationToken cancellationToken)
    {
        string normalizedName = ValidateName(name);
        int version = ValidateDefinitionVersion(definitionVersion);
        string payload = ValidateDefinitionJson(definitionJson);
        await using MediaDesktopDbContext context =
            await _contextFactory.CreateDbContextAsync(cancellationToken);
        var row = new SavedViewRow
        {
            Id = Guid.NewGuid(),
            Name = normalizedName,
            Version = 1,
            DefinitionVersion = version,
            DefinitionJson = payload
        };
        context.SavedViews.Add(row);
        await context.SaveChangesAsync(cancellationToken);
        return ToContract(row);
    }

    public async Task<SavedViewWriteResult> TryUpdateDefinitionAsync(
        Guid id,
        long expectedVersion,
        int definitionVersion,
        string definitionJson,
        CancellationToken cancellationToken)
    {
        ValidateCas(id, expectedVersion);
        int version = ValidateDefinitionVersion(definitionVersion);
        string payload = ValidateDefinitionJson(definitionJson);
        return await MutateAsync(
            id,
            expectedVersion,
            (context, token) => context.SavedViews
                .Where(row => row.Id == id
                    && row.Version == expectedVersion)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(
                            row => row.DefinitionVersion,
                            version)
                        .SetProperty(
                            row => row.DefinitionJson,
                            payload)
                        .SetProperty(
                            row => row.Version,
                            row => row.Version + 1),
                    token),
            cancellationToken);
    }

    public async Task<SavedViewWriteResult> TryRenameAsync(
        Guid id,
        long expectedVersion,
        string name,
        CancellationToken cancellationToken)
    {
        ValidateCas(id, expectedVersion);
        string normalizedName = ValidateName(name);
        return await MutateAsync(
            id,
            expectedVersion,
            (context, token) => context.SavedViews
                .Where(row => row.Id == id
                    && row.Version == expectedVersion)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(row => row.Name, normalizedName)
                        .SetProperty(
                            row => row.Version,
                            row => row.Version + 1),
                    token),
            cancellationToken);
    }

    public async Task<SavedViewWriteResult> TryDeleteAsync(
        Guid id,
        long expectedVersion,
        CancellationToken cancellationToken)
    {
        ValidateCas(id, expectedVersion);
        await using MediaDesktopDbContext context =
            await _contextFactory.CreateDbContextAsync(cancellationToken);
        int affected = await context.SavedViews
            .Where(row => row.Id == id
                && row.Version == expectedVersion)
            .ExecuteDeleteAsync(cancellationToken);
        if (affected == 1)
        {
            return new(SavedViewWriteStatus.Saved, null);
        }
        bool exists = await context.SavedViews
            .AsNoTracking()
            .AnyAsync(row => row.Id == id, cancellationToken);
        return new(
            exists
                ? SavedViewWriteStatus.VersionConflict
                : SavedViewWriteStatus.NotFound,
            null);
    }

    public async Task<SavedViewReferenceRepairWriteResult>
        TryRemoveInvalidReferenceAsync(
            Guid id,
            long expectedVersion,
            int expectedDefinitionVersion,
            string expectedDefinitionJson,
            SavedViewReference removed,
            int definitionVersion,
            string definitionJson,
            IReadOnlyList<SavedViewReference> remainingReferences,
            CancellationToken cancellationToken)
    {
        ValidateCas(id, expectedVersion);
        _ = ValidateDefinitionVersion(expectedDefinitionVersion);
        _ = ValidateDefinitionJson(expectedDefinitionJson);
        if (removed is null
            || !Enum.IsDefined(removed.Kind)
            || removed.Id == Guid.Empty
            || remainingReferences is null)
        {
            throw new ArgumentException(
                SavedViewIssueCode.InvalidIdentity,
                nameof(removed));
        }
        int newDefinitionVersion =
            ValidateDefinitionVersion(definitionVersion);
        string payload = ValidateDefinitionJson(definitionJson);
        SavedViewReference[] requestedReferences = remainingReferences
            .Append(removed)
            .Distinct()
            .ToArray();
        if (requestedReferences.Any(reference =>
            reference is null
            || !Enum.IsDefined(reference.Kind)
            || reference.Id == Guid.Empty))
        {
            throw new ArgumentException(
                SavedViewIssueCode.InvalidIdentity,
                nameof(remainingReferences));
        }

        await using MediaDesktopDbContext context =
            await _contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction =
            await context.Database.BeginTransactionAsync(cancellationToken);
        SavedLibraryView? current = await ReadBoundedRowAsync(
            context,
            id,
            cancellationToken);
        if (current is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new(
                SavedViewReferenceRepairWriteStatus.NotFound,
                null);
        }
        if (current.Version != expectedVersion
            || current.DefinitionVersion != expectedDefinitionVersion
            || current.DefinitionJson != expectedDefinitionJson)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new(
                SavedViewReferenceRepairWriteStatus.VersionConflict,
                current);
        }

        Guid[] ids = requestedReferences
            .Select(reference => reference.Id)
            .Distinct()
            .ToArray();
        TaxonomyTermRow[] terms = await context.TaxonomyTerms
            .AsNoTracking()
            .Where(row => ids.Contains(row.Id))
            .ToArrayAsync(cancellationToken);
        Dictionary<Guid, string> kinds = terms
            .GroupBy(row => row.Id)
            .Where(group => group.Count() == 1)
            .ToDictionary(
                group => group.Key,
                group => group.Single().Kind);
        bool removedStillValid =
            kinds.TryGetValue(removed.Id, out string? removedKind)
            && StringComparer.OrdinalIgnoreCase.Equals(
                removedKind,
                KindKey(removed.Kind));
        bool remainingValid = remainingReferences.All(reference =>
            kinds.TryGetValue(reference.Id, out string? storedKind)
            && StringComparer.OrdinalIgnoreCase.Equals(
                storedKind,
                KindKey(reference.Kind)));
        if (removedStillValid || !remainingValid)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new(
                SavedViewReferenceRepairWriteStatus.ReferenceChanged,
                current);
        }

        int affected = await context.SavedViews
            .Where(row => row.Id == id
                && row.Version == expectedVersion
                && row.DefinitionVersion == expectedDefinitionVersion
                && row.DefinitionJson == expectedDefinitionJson)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(
                        row => row.DefinitionVersion,
                        newDefinitionVersion)
                    .SetProperty(
                        row => row.DefinitionJson,
                        payload)
                    .SetProperty(
                        row => row.Version,
                        row => row.Version + 1),
                cancellationToken);
        if (affected != 1)
        {
            await transaction.RollbackAsync(cancellationToken);
            bool exists = await context.SavedViews
                .AsNoTracking()
                .AnyAsync(row => row.Id == id, cancellationToken);
            return new(
                exists
                    ? SavedViewReferenceRepairWriteStatus.VersionConflict
                    : SavedViewReferenceRepairWriteStatus.NotFound,
                exists
                    ? await ReadBoundedRowAsync(
                        context,
                        id,
                        cancellationToken)
                    : null);
        }

        SavedLibraryView saved = await ReadBoundedRowAsync(
            context,
            id,
            cancellationToken)
            ?? throw StoreContractFailure();
        await transaction.CommitAsync(cancellationToken);
        return new(
            SavedViewReferenceRepairWriteStatus.Saved,
            saved);
    }

    public async Task<SavedViewReferenceRepairWriteResult>
        TryRemoveInvalidReferencesAsync(
            Guid id,
            long expectedVersion,
            int expectedDefinitionVersion,
            string expectedDefinitionJson,
            IReadOnlyList<SavedViewReference> expectedReferences,
            IReadOnlyList<SavedViewReference> invalidReferences,
            int definitionVersion,
            string definitionJson,
            IReadOnlyList<SavedViewReference> remainingReferences,
            CancellationToken cancellationToken)
    {
        ValidateCas(id, expectedVersion);
        _ = ValidateDefinitionVersion(expectedDefinitionVersion);
        _ = ValidateDefinitionJson(expectedDefinitionJson);
        int newDefinitionVersion =
            ValidateDefinitionVersion(definitionVersion);
        string payload = ValidateDefinitionJson(definitionJson);
        SavedViewReference[] expected =
            RequireReferences(expectedReferences, nameof(expectedReferences));
        SavedViewReference[] invalid =
            RequireReferences(invalidReferences, nameof(invalidReferences));
        SavedViewReference[] remaining =
            RequireReferences(
                remainingReferences,
                nameof(remainingReferences),
                allowEmpty: true);
        if (invalid.Length == 0)
        {
            throw new ArgumentException(
                SavedViewIssueCode.InvalidIdentity,
                nameof(invalidReferences));
        }
        var invalidSet =
            new HashSet<SavedViewReference>(invalid);
        var remainingSet =
            new HashSet<SavedViewReference>(remaining);
        if (invalidSet.Overlaps(remainingSet)
            || invalidSet.Count + remainingSet.Count
                != expected.Length
            || !invalidSet.Union(remainingSet).ToHashSet()
                .SetEquals(expected))
        {
            throw new ArgumentException(
                SavedViewIssueCode.InvalidIdentity,
                nameof(invalidReferences));
        }

        await using MediaDesktopDbContext context =
            await _contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction =
            await context.Database.BeginTransactionAsync(cancellationToken);
        SavedLibraryView? current = await ReadBoundedRowAsync(
            context,
            id,
            cancellationToken);
        if (current is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new(
                SavedViewReferenceRepairWriteStatus.NotFound,
                null);
        }
        if (current.Version != expectedVersion
            || current.DefinitionVersion != expectedDefinitionVersion
            || current.DefinitionJson != expectedDefinitionJson)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new(
                SavedViewReferenceRepairWriteStatus.VersionConflict,
                current);
        }

        Guid[] ids = expected
            .Select(reference => reference.Id)
            .Distinct()
            .ToArray();
        TaxonomyTermRow[] terms = await context.TaxonomyTerms
            .AsNoTracking()
            .Where(row => ids.Contains(row.Id))
            .ToArrayAsync(cancellationToken);
        Dictionary<Guid, string> kinds = terms
            .GroupBy(row => row.Id)
            .Where(group => group.Count() == 1)
            .ToDictionary(
                group => group.Key,
                group => group.Single().Kind);
        bool selectedReferenceRecovered = invalid.Any(reference =>
            IsValidReference(reference, kinds));
        bool completeRemainingStateValid = remaining.All(reference =>
            IsValidReference(reference, kinds));
        if (selectedReferenceRecovered || !completeRemainingStateValid)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new(
                SavedViewReferenceRepairWriteStatus.ReferenceChanged,
                current);
        }

        int affected = await context.SavedViews
            .Where(row => row.Id == id
                && row.Version == expectedVersion
                && row.DefinitionVersion == expectedDefinitionVersion
                && row.DefinitionJson == expectedDefinitionJson)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(
                        row => row.DefinitionVersion,
                        newDefinitionVersion)
                    .SetProperty(row => row.DefinitionJson, payload)
                    .SetProperty(
                        row => row.Version,
                        row => row.Version + 1),
                cancellationToken);
        if (affected != 1)
        {
            await transaction.RollbackAsync(cancellationToken);
            bool exists = await context.SavedViews
                .AsNoTracking()
                .AnyAsync(row => row.Id == id, cancellationToken);
            return new(
                exists
                    ? SavedViewReferenceRepairWriteStatus.VersionConflict
                    : SavedViewReferenceRepairWriteStatus.NotFound,
                exists
                    ? await ReadBoundedRowAsync(
                        context,
                        id,
                        cancellationToken)
                    : null);
        }

        SavedLibraryView saved = await ReadBoundedRowAsync(
            context,
            id,
            cancellationToken)
            ?? throw StoreContractFailure();
        await transaction.CommitAsync(cancellationToken);
        return new(
            SavedViewReferenceRepairWriteStatus.Saved,
            saved);
    }

    private static string KindKey(SavedViewReferenceKind kind) =>
        kind.ToString().ToLowerInvariant();

    private static bool IsValidReference(
        SavedViewReference reference,
        IReadOnlyDictionary<Guid, string> kinds) =>
        kinds.TryGetValue(reference.Id, out string? storedKind)
        && StringComparer.OrdinalIgnoreCase.Equals(
            storedKind,
            KindKey(reference.Kind));

    private static SavedViewReference[] RequireReferences(
        IReadOnlyList<SavedViewReference>? references,
        string parameterName,
        bool allowEmpty = false)
    {
        if (references is null
            || references.Any(reference =>
                reference is null
                || !Enum.IsDefined(reference.Kind)
                || reference.Id == Guid.Empty))
        {
            throw new ArgumentException(
                SavedViewIssueCode.InvalidIdentity,
                parameterName);
        }
        SavedViewReference[] distinct = references
            .Distinct()
            .ToArray();
        if (distinct.Length != references.Count
            || !allowEmpty && distinct.Length == 0)
        {
            throw new ArgumentException(
                SavedViewIssueCode.InvalidIdentity,
                parameterName);
        }
        return distinct;
    }

    private async Task<SavedViewWriteResult> MutateAsync(
        Guid id,
        long expectedVersion,
        Func<
            MediaDesktopDbContext,
            CancellationToken,
            Task<int>> mutate,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await _contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction =
            await context.Database.BeginTransactionAsync(cancellationToken);
        int affected = await mutate(context, cancellationToken);
        if (affected == 1)
        {
            SavedLibraryView row =
                await ReadBoundedRowAsync(
                    context,
                    id,
                    cancellationToken)
                ?? throw StoreContractFailure();
            await transaction.CommitAsync(cancellationToken);
            return new(SavedViewWriteStatus.Saved, row);
        }
        await transaction.RollbackAsync(cancellationToken);
        bool exists = await context.SavedViews
            .AsNoTracking()
            .AnyAsync(row => row.Id == id, cancellationToken);
        return new(
            exists
                ? SavedViewWriteStatus.VersionConflict
                : SavedViewWriteStatus.NotFound,
            null);
    }

    private static SavedLibraryView ToContract(SavedViewRow row) =>
        new(
            row.Id,
            row.Name,
            row.Version,
            row.DefinitionVersion,
            row.DefinitionJson);

    private static async Task<SavedLibraryView?> ReadBoundedRowAsync(
        MediaDesktopDbContext context,
        Guid id,
        CancellationToken cancellationToken)
    {
        await RequirePayloadBudgetAsync(
            context,
            id,
            cancellationToken);
        await using DbCommand command = CreateCommand(
            context,
            """
            SELECT id,
                   name,
                   version,
                   definition_version,
                   CAST(definition_json AS BLOB)
            FROM saved_views
            WHERE upper(id) = upper($id)
            """);
        AddParameter(command, "$id", id.ToString());
        await using DbDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken);
        SavedLibraryView? row = null;
        if (await reader.ReadAsync(cancellationToken))
        {
            row = ReadRow(reader);
        }
        if (await reader.ReadAsync(cancellationToken))
        {
            throw StoreContractFailure();
        }
        return row;
    }

    private static async Task RequirePayloadBudgetAsync(
        MediaDesktopDbContext context,
        Guid? id,
        CancellationToken cancellationToken)
    {
        await using DbCommand command = CreateCommand(
            context,
            id is null
                ? """
                  SELECT COUNT(*)
                  FROM saved_views
                  WHERE length(CAST(definition_json AS BLOB)) > $maximum
                  """
                : """
                  SELECT COUNT(*)
                  FROM saved_views
                  WHERE upper(id) = upper($id)
                    AND length(CAST(definition_json AS BLOB)) > $maximum
                  """);
        AddParameter(
            command,
            "$maximum",
            SavedViewLimits.MaximumDefinitionBytes);
        if (id is { } value)
        {
            AddParameter(command, "$id", value.ToString());
        }
        long oversized = Convert.ToInt64(
            await command.ExecuteScalarAsync(cancellationToken),
            System.Globalization.CultureInfo.InvariantCulture);
        if (oversized != 0)
        {
            throw new InvalidDataException(
                SavedViewIssueCode.DefinitionTooLarge);
        }
    }

    private static DbCommand CreateCommand(
        MediaDesktopDbContext context,
        string commandText)
    {
        DbCommand command =
            context.Database.GetDbConnection().CreateCommand();
        command.CommandText = commandText;
        command.Transaction =
            context.Database.CurrentTransaction?.GetDbTransaction();
        return command;
    }

    private static void AddParameter(
        DbCommand command,
        string name,
        object value)
    {
        DbParameter parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static SavedLibraryView ReadRow(DbDataReader reader)
    {
        string? idText = reader.IsDBNull(0)
            ? null
            : reader.GetString(0);
        string? name = reader.IsDBNull(1)
            ? null
            : reader.GetString(1);
        byte[]? payloadBytes = reader.IsDBNull(4)
            ? null
            : reader.GetFieldValue<byte[]>(4);
        if (idText is null
            || !Guid.TryParseExact(
                idText,
                "D",
                out Guid id)
            || id == Guid.Empty
            || name is null
            || payloadBytes is null)
        {
            throw StoreContractFailure();
        }

        string payload;
        try
        {
            payload = StrictUtf8.GetString(payloadBytes);
        }
        catch (DecoderFallbackException exception)
        {
            throw StoreContractFailure(exception);
        }
        return new SavedLibraryView(
            id,
            name,
            reader.GetInt64(2),
            reader.GetInt32(3),
            payload);
    }

    private static void ValidateCas(Guid id, long expectedVersion)
    {
        if (id == Guid.Empty)
        {
            throw InvalidIdentity();
        }
        if (expectedVersion < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(expectedVersion));
        }
    }

    private static string ValidateName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        string value = name.Trim();
        if (value.Length == 0
            || value.Length > SavedViewLimits.MaximumNameLength
            || value.Any(char.IsControl))
        {
            throw new ArgumentException(
                SavedViewIssueCode.InvalidName,
                nameof(name));
        }
        try
        {
            _ = StrictUtf8.GetByteCount(value);
        }
        catch (EncoderFallbackException exception)
        {
            throw new ArgumentException(
                SavedViewIssueCode.InvalidName,
                nameof(name),
                exception);
        }
        return value;
    }

    private static int ValidateDefinitionVersion(int version)
    {
        if (version < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(version));
        }
        return version;
    }

    private static string ValidateDefinitionJson(string definitionJson)
    {
        ArgumentNullException.ThrowIfNull(definitionJson);
        int byteCount;
        try
        {
            byteCount = StrictUtf8.GetByteCount(definitionJson);
        }
        catch (EncoderFallbackException exception)
        {
            throw new ArgumentException(
                SavedViewIssueCode.InvalidDefinition,
                nameof(definitionJson),
                exception);
        }
        if (byteCount > SavedViewLimits.MaximumDefinitionBytes)
        {
            throw new ArgumentException(
                SavedViewIssueCode.DefinitionTooLarge,
                nameof(definitionJson));
        }
        return definitionJson;
    }

    private static ArgumentException InvalidIdentity() =>
        new(SavedViewIssueCode.InvalidIdentity);

    private static InvalidDataException StoreContractFailure(
        Exception? innerException = null) =>
        new(
            SavedViewIssueCode.StoreFailed,
            innerException);
}
