using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Application.Analysis;

public static class AnalysisIntentCanonicalIdentity
{
    public const string SchemaIdentity = "tracefold.analysis.intent.v1";

    public static string ComputeFingerprint(AnalysisIntentIdentity intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        string canonical = AnalysisCanonicalJson.Serialize(IntentValue(intent));
        return AnalysisCanonicalJson.ComputeSha256(
            $"{SchemaIdentity}\n{canonical}");
    }

    internal static AnalysisCanonicalValue LocatorValue(
        AnalysisLocator locator)
    {
        ArgumentNullException.ThrowIfNull(locator);
        return locator switch
        {
            AnalysisWholeAssetLocator => AnalysisCanonicalValue.FromObject(
            [
                new(
                    "kind",
                    AnalysisCanonicalValue.FromString(
                        AnalysisLocatorKind.WholeAsset.ToString())),
                new(
                    "locatorSchemaVersion",
                    AnalysisCanonicalValue.FromInteger(1))
            ]),
            AnalysisPageRegionLocator page =>
                AnalysisCanonicalValue.FromObject(
                [
                    new(
                        "height",
                        AnalysisCanonicalValue.FromInteger(page.Height)),
                    new(
                        "kind",
                        AnalysisCanonicalValue.FromString(
                            AnalysisLocatorKind.PageRegion.ToString())),
                    new(
                        "left",
                        AnalysisCanonicalValue.FromInteger(page.Left)),
                    new(
                        "locatorSchemaVersion",
                        AnalysisCanonicalValue.FromInteger(1)),
                    new(
                        "pageId",
                        AnalysisCanonicalValue.FromString(
                            page.PageId.ToString("N"))),
                    new(
                        "top",
                        AnalysisCanonicalValue.FromInteger(page.Top)),
                    new(
                        "width",
                        AnalysisCanonicalValue.FromInteger(page.Width))
                ]),
            AnalysisAudioRangeLocator audio =>
                AnalysisCanonicalValue.FromObject(
                [
                    new(
                        "endMilliseconds",
                        AnalysisCanonicalValue.FromInteger(
                            audio.EndMilliseconds)),
                    new(
                        "kind",
                        AnalysisCanonicalValue.FromString(
                            AnalysisLocatorKind.AudioRange.ToString())),
                    new(
                        "locatorSchemaVersion",
                        AnalysisCanonicalValue.FromInteger(1)),
                    new(
                        "startMilliseconds",
                        AnalysisCanonicalValue.FromInteger(
                            audio.StartMilliseconds)),
                    new(
                        "trackId",
                        AnalysisCanonicalValue.FromString(
                            audio.TrackId.ToString("N")))
                ]),
            AnalysisFaceRegionLocator face =>
                AnalysisCanonicalValue.FromObject(
                [
                    new(
                        "faceOrdinal",
                        AnalysisCanonicalValue.FromInteger(
                            face.FaceOrdinal)),
                    new(
                        "height",
                        AnalysisCanonicalValue.FromInteger(face.Height)),
                    new(
                        "kind",
                        AnalysisCanonicalValue.FromString(
                            AnalysisLocatorKind.FaceRegion.ToString())),
                    new(
                        "left",
                        AnalysisCanonicalValue.FromInteger(face.Left)),
                    new(
                        "locatorSchemaVersion",
                        AnalysisCanonicalValue.FromInteger(1)),
                    new(
                        "pageId",
                        AnalysisCanonicalValue.FromString(
                            face.PageId.ToString("N"))),
                    new(
                        "top",
                        AnalysisCanonicalValue.FromInteger(face.Top)),
                    new(
                        "width",
                        AnalysisCanonicalValue.FromInteger(face.Width))
                ]),
            _ => throw new AnalysisContractException(
                AnalysisContractCode.InvalidIdentity)
        };
    }

    private static AnalysisCanonicalValue IntentValue(
        AnalysisIntentIdentity intent)
    {
        AnalysisInputVersions versions = intent.InputVersions;
        AnalysisProcessorIdentity processor = intent.Processor;
        return AnalysisCanonicalValue.FromObject(
        [
            new(
                "assetId",
                AnalysisCanonicalValue.FromString(
                    intent.AssetId.ToString("N"))),
            new(
                "capability",
                AnalysisCanonicalValue.FromString(
                    processor.Capability.ToString())),
            new(
                "inputVersions",
                AnalysisCanonicalValue.FromObject(
                [
                    new(
                        "metadataVersion",
                        versions.MetadataVersion is long metadataVersion
                            ? AnalysisCanonicalValue.FromInteger(metadataVersion)
                            : AnalysisCanonicalValue.Null),
                    new(
                        "pageOrderVersion",
                        versions.PageOrderVersion is long pageOrderVersion
                            ? AnalysisCanonicalValue.FromInteger(pageOrderVersion)
                            : AnalysisCanonicalValue.Null),
                    new(
                        "sourceSha256",
                        AnalysisCanonicalValue.FromString(
                            versions.SourceSha256))
                ])),
            new(
                "inputDependencies",
                AnalysisCanonicalValue.FromInteger(
                    (int)processor.InputDependencies)),
            new(
                "locator",
                LocatorValue(intent.Locator)),
            new(
                "modelKey",
                processor.ModelKey is null
                    ? AnalysisCanonicalValue.Null
                    : AnalysisCanonicalValue.FromString(processor.ModelKey)),
            new(
                "modelVersion",
                processor.ModelVersion is null
                    ? AnalysisCanonicalValue.Null
                    : AnalysisCanonicalValue.FromString(processor.ModelVersion)),
            new(
                "parameterFingerprint",
                AnalysisCanonicalValue.FromString(
                    intent.ParameterFingerprint)),
            new(
                "processorKey",
                AnalysisCanonicalValue.FromString(
                    processor.ProcessorKey)),
            new(
                "processorVersion",
                AnalysisCanonicalValue.FromString(
                    processor.ProcessorVersion)),
            new(
                "spaceId",
                AnalysisCanonicalValue.FromString(
                    intent.SpaceId.ToString("N")))
        ]);
    }
}
