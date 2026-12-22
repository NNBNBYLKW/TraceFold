using System.Globalization;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

/// <summary>
/// Standalone acknowledgement row for a future existing-context EF mapping.
/// The row is historical data and does not create live generation authority.
/// </summary>
internal sealed class AnalysisGenerationControlPersistenceRow
{
    public int SchemaVersion { get; set; } =
        AnalysisPersistenceRowCodec.CurrentSchemaVersion;

    public Guid OperationId { get; set; }

    public AnalysisGenerationControlKind Kind { get; set; }

    public Guid SpaceId { get; set; }

    public AnalysisGenerationDimension? Dimension { get; set; }

    public Guid? PreviousSpaceId { get; set; }

    public long? PreviousSourceRevision { get; set; }

    public long? PreviousRestoreGeneration { get; set; }

    public long? PreviousRevocationGeneration { get; set; }

    public Guid NextSpaceId { get; set; }

    public long NextSourceRevision { get; set; }

    public long NextRestoreGeneration { get; set; }

    public long NextRevocationGeneration { get; set; }

    public Guid EventId { get; set; }

    public AnalysisGenerationEventKind EventKind { get; set; }

    public Guid EventSpaceId { get; set; }

    public long EventSequence { get; set; }

    public DateTimeOffset EventRecordedAtUtc { get; set; }

    public required string EffectFingerprint { get; set; }

    public DateTimeOffset AppliedAtUtc { get; set; }

    public required string RecordSha256 { get; set; }
}

internal static class AnalysisGenerationControlPersistenceRowCodec
{
    public static AnalysisGenerationControlPersistenceRow Encode(
        AnalysisGenerationControlRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        Guid operationId = AnalysisPersistenceRowCodec.RequireGuid(
            record.OperationId,
            "generationControl.OperationId");
        Guid spaceId = AnalysisPersistenceRowCodec.RequireGuid(
            record.SpaceId,
            "generationControl.SpaceId");
        if (!Enum.IsDefined(record.Kind))
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Stored generation-control kind is invalid.");
        }

        AnalysisGenerationDimension? dimension =
            record.Dimension is AnalysisGenerationDimension actualDimension
                ? Enum.IsDefined(actualDimension)
                    ? actualDimension
                    : throw AnalysisPersistenceRowCodec.Invalid(
                        "Stored generation-control dimension is invalid.")
                : null;
        AnalysisGrantSourceGeneration? previous =
            record.PreviousGeneration;
        Guid? previousSpaceId = previous is null
            ? null
            : AnalysisPersistenceRowCodec.RequireGuid(
                previous.SpaceId,
                "generationControl.PreviousSpaceId");
        long? previousSourceRevision =
            previous?.SourceRevision;
        long? previousRestoreGeneration =
            previous?.RestoreGeneration;
        long? previousRevocationGeneration =
            previous?.RevocationGeneration;

        AnalysisGrantSourceGeneration next =
            record.Generation
            ?? throw AnalysisPersistenceRowCodec.InvalidIdentityFailure(
                "generationControl.Next generation is required.");
        Guid nextSpaceId = AnalysisPersistenceRowCodec.RequireGuid(
            next.SpaceId,
            "generationControl.NextSpaceId");
        AnalysisGenerationEventBinding eventBinding =
            record.EventBinding
            ?? throw AnalysisPersistenceRowCodec.InvalidIdentityFailure(
                "generationControl.EventBinding is required.");
        if (!Enum.IsDefined(eventBinding.Kind))
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Stored generation-control event kind is invalid.");
        }

        DateTimeOffset eventRecordedAtUtc =
            AnalysisPersistenceRowCodec.RequireUtc(
                eventBinding.RecordedAtUtc,
                "generationControl.EventRecordedAtUtc");
        DateTimeOffset appliedAtUtc =
            AnalysisPersistenceRowCodec.RequireUtc(
                record.AppliedAtUtc,
                "generationControl.AppliedAtUtc");
        string effectFingerprint =
            AnalysisPersistenceRowCodec.RequireSha256(
                record.EffectFingerprint,
                "generationControl.EffectFingerprint");
        var row = new AnalysisGenerationControlPersistenceRow
        {
            OperationId = operationId,
            Kind = record.Kind,
            SpaceId = spaceId,
            Dimension = dimension,
            PreviousSpaceId = previousSpaceId,
            PreviousSourceRevision = previousSourceRevision,
            PreviousRestoreGeneration = previousRestoreGeneration,
            PreviousRevocationGeneration = previousRevocationGeneration,
            NextSpaceId = nextSpaceId,
            NextSourceRevision = next.SourceRevision,
            NextRestoreGeneration = next.RestoreGeneration,
            NextRevocationGeneration = next.RevocationGeneration,
            EventId = AnalysisPersistenceRowCodec.RequireGuid(
                eventBinding.EventId,
                "generationControl.EventId"),
            EventKind = eventBinding.Kind,
            EventSpaceId = AnalysisPersistenceRowCodec.RequireGuid(
                eventBinding.SpaceId,
                "generationControl.EventSpaceId"),
            EventSequence = eventBinding.EventSequence,
            EventRecordedAtUtc = eventRecordedAtUtc,
            EffectFingerprint = effectFingerprint,
            AppliedAtUtc = appliedAtUtc,
            RecordSha256 = string.Empty
        };
        row.RecordSha256 = ComputeRecordSha256(row);
        return row;
    }

    public static AnalysisGenerationControlRecord Decode(
        AnalysisGenerationControlPersistenceRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        AnalysisPersistenceRowCodec.RequireSchema(row.SchemaVersion);
        if (!Enum.IsDefined(row.Kind))
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Stored generation-control kind is invalid.");
        }
        if (!Enum.IsDefined(row.EventKind))
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Stored generation-control event kind is invalid.");
        }

        AnalysisGenerationDimension? dimension = null;
        if (row.Dimension is AnalysisGenerationDimension actualDimension)
        {
            if (!Enum.IsDefined(actualDimension))
            {
                throw AnalysisPersistenceRowCodec.Invalid(
                    "Stored generation-control dimension is invalid.");
            }
            dimension = actualDimension;
        }

        Guid? previousSpaceId =
            AnalysisPersistenceRowCodec.RequireOptionalGuid(
                row.PreviousSpaceId,
                "generationControl.PreviousSpaceId");
        long? previousSourceRevision =
            row.PreviousSourceRevision;
        long? previousRestoreGeneration =
            row.PreviousRestoreGeneration;
        long? previousRevocationGeneration =
            row.PreviousRevocationGeneration;
        int previousFieldCount =
            (previousSpaceId is null ? 0 : 1)
            + (previousSourceRevision is null ? 0 : 1)
            + (previousRestoreGeneration is null ? 0 : 1)
            + (previousRevocationGeneration is null ? 0 : 1);
        if (previousFieldCount is not (0 or 4))
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Stored previous generation must be null or complete.");
        }

        var normalized = new AnalysisGenerationControlPersistenceRow
        {
            SchemaVersion = row.SchemaVersion,
            OperationId = AnalysisPersistenceRowCodec.RequireGuid(
                row.OperationId,
                "generationControl.OperationId"),
            Kind = row.Kind,
            SpaceId = AnalysisPersistenceRowCodec.RequireGuid(
                row.SpaceId,
                "generationControl.SpaceId"),
            Dimension = dimension,
            PreviousSpaceId = previousSpaceId,
            PreviousSourceRevision = previousSourceRevision,
            PreviousRestoreGeneration = previousRestoreGeneration,
            PreviousRevocationGeneration =
                previousRevocationGeneration,
            NextSpaceId = AnalysisPersistenceRowCodec.RequireGuid(
                row.NextSpaceId,
                "generationControl.NextSpaceId"),
            NextSourceRevision = row.NextSourceRevision,
            NextRestoreGeneration = row.NextRestoreGeneration,
            NextRevocationGeneration =
                row.NextRevocationGeneration,
            EventId = AnalysisPersistenceRowCodec.RequireGuid(
                row.EventId,
                "generationControl.EventId"),
            EventKind = row.EventKind,
            EventSpaceId = AnalysisPersistenceRowCodec.RequireGuid(
                row.EventSpaceId,
                "generationControl.EventSpaceId"),
            EventSequence = row.EventSequence,
            EventRecordedAtUtc =
                AnalysisPersistenceRowCodec.RequireUtc(
                    row.EventRecordedAtUtc,
                    "generationControl.EventRecordedAtUtc"),
            EffectFingerprint =
                AnalysisPersistenceRowCodec.RequireSha256(
                    row.EffectFingerprint,
                    "generationControl.EffectFingerprint"),
            AppliedAtUtc =
                AnalysisPersistenceRowCodec.RequireUtc(
                    row.AppliedAtUtc,
                    "generationControl.AppliedAtUtc"),
            RecordSha256 = string.Empty
        };
        string storedRecordSha256 =
            AnalysisPersistenceRowCodec.RequireSha256(
                row.RecordSha256,
                "generationControl.RecordSha256");
        if (!string.Equals(
                storedRecordSha256,
                ComputeRecordSha256(normalized),
                StringComparison.Ordinal))
        {
            throw AnalysisPersistenceRowCodec.InvalidHashFailure(
                "Stored generation-control hash does not match.");
        }

        try
        {
            AnalysisGrantSourceGeneration? previous = null;
            if (previousFieldCount == 4)
            {
                if (previousSpaceId is not Guid previousSpaceIdValue
                    || previousSourceRevision
                        is not long previousSourceRevisionValue
                    || previousRestoreGeneration
                        is not long previousRestoreGenerationValue
                    || previousRevocationGeneration
                        is not long previousRevocationGenerationValue)
                {
                    throw AnalysisPersistenceRowCodec.Invalid(
                        "Stored previous generation is incomplete.");
                }
                previous = new AnalysisGrantSourceGeneration(
                    previousSpaceIdValue,
                    previousSourceRevisionValue,
                    previousRestoreGenerationValue,
                    previousRevocationGenerationValue);
            }
            var next = new AnalysisGrantSourceGeneration(
                normalized.NextSpaceId,
                normalized.NextSourceRevision,
                normalized.NextRestoreGeneration,
                normalized.NextRevocationGeneration);
            var eventBinding = new AnalysisGenerationEventBinding(
                normalized.EventId,
                normalized.EventKind,
                normalized.EventSpaceId,
                normalized.EventSequence,
                normalized.EventRecordedAtUtc);
            return AnalysisGenerationControlRecord.Restore(
                normalized.OperationId,
                normalized.Kind,
                normalized.SpaceId,
                normalized.Dimension,
                previous,
                next,
                eventBinding,
                normalized.EffectFingerprint,
                normalized.AppliedAtUtc);
        }
        catch (AnalysisContractException)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Stored generation-control row violates the generation record contract.");
        }
    }

    private static string ComputeRecordSha256(
        AnalysisGenerationControlPersistenceRow row)
    {
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                Text("appliedAtUtc", Utc(row.AppliedAtUtc)),
                Text("effectFingerprint", row.EffectFingerprint),
                Text("eventId", row.EventId),
                Text("eventKind", row.EventKind.ToString()),
                Text(
                    "eventRecordedAtUtc",
                    Utc(row.EventRecordedAtUtc)),
                Text("eventSequence", row.EventSequence),
                Text("eventSpaceId", row.EventSpaceId),
                Text("kind", row.Kind.ToString()),
                Text(
                    "nextRestoreGeneration",
                    row.NextRestoreGeneration),
                Text(
                    "nextRevocationGeneration",
                    row.NextRevocationGeneration),
                Text("nextSourceRevision", row.NextSourceRevision),
                Text("nextSpaceId", row.NextSpaceId),
                Text("operationId", row.OperationId),
                Text(
                    "previousRestoreGeneration",
                    row.PreviousRestoreGeneration),
                Text(
                    "previousRevocationGeneration",
                    row.PreviousRevocationGeneration),
                Text(
                    "previousSourceRevision",
                    row.PreviousSourceRevision),
                Text("previousSpaceId", row.PreviousSpaceId),
                Text(
                    "dimension",
                    row.Dimension
                        is AnalysisGenerationDimension dimension
                        ? dimension.ToString()
                        : null),
                Text("schemaVersion", row.SchemaVersion),
                Text("spaceId", row.SpaceId)
            ]));
        return AnalysisCanonicalJson.ComputeSha256(
            $"tracefold.analysis.generation-control-row.v1\n{canonical}");
    }

    private static string Utc(DateTimeOffset value) =>
        value.ToUniversalTime().ToString(
            "O",
            CultureInfo.InvariantCulture);

    private static KeyValuePair<string, AnalysisCanonicalValue> Text(
        string name,
        string? value) =>
        new(
            name,
            value is null
                ? AnalysisCanonicalValue.Null
                : AnalysisCanonicalValue.FromString(value));

    private static KeyValuePair<string, AnalysisCanonicalValue> Text(
        string name,
        Guid? value) =>
        Text(name, value?.ToString("N"));

    private static KeyValuePair<string, AnalysisCanonicalValue> Text(
        string name,
        long value) =>
        new(name, AnalysisCanonicalValue.FromInteger(value));

    private static KeyValuePair<string, AnalysisCanonicalValue> Text(
        string name,
        long? value) =>
        new(
            name,
            value is long actual
                ? AnalysisCanonicalValue.FromInteger(actual)
                : AnalysisCanonicalValue.Null);
}
