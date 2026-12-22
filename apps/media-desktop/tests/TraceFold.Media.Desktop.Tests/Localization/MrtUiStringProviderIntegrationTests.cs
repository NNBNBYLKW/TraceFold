using System.Text.Json;
using TraceFold.Media.Desktop.Localization;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Localization;

public sealed class MrtUiStringProviderIntegrationTests(
    ITestOutputHelper output)
{
    [Fact]
    public void Explicit_pri_and_context_resolve_both_languages_without_fallback()
    {
        string? enabled = Environment.GetEnvironmentVariable(
            "TRACEFOLD_MRT_PROBE");
        string? priPath = Environment.GetEnvironmentVariable(
            "TRACEFOLD_MRT_PRI_PATH");
        string? expectedPath = Environment.GetEnvironmentVariable(
            "TRACEFOLD_MRT_EXPECTED_RESOURCES_PATH");
        if (!StringComparer.Ordinal.Equals(enabled, "1")
            || string.IsNullOrWhiteSpace(priPath)
            || string.IsNullOrWhiteSpace(expectedPath))
        {
            Assert.Skip(
                "Set TRACEFOLD_MRT_PROBE=1, TRACEFOLD_MRT_PRI_PATH and "
                + "TRACEFOLD_MRT_EXPECTED_RESOURCES_PATH to enable this "
                + "read-only MRT integration test.");
        }

        string verifiedPriPath = priPath!;
        string verifiedExpectedPath = expectedPath!;
        Assert.True(
            File.Exists(verifiedPriPath),
            "The explicit PRI does not exist.");
        Assert.True(
            File.Exists(verifiedExpectedPath),
            "The explicit expected-resource table does not exist.");
        using JsonDocument expected = JsonDocument.Parse(
            File.ReadAllText(verifiedExpectedPath));
        JsonElement samples = expected.RootElement.GetProperty("samples");

        foreach (string language in new[] { "zh-Hans", "en-US" })
        {
            var provider = new MrtUiStringProvider(verifiedPriPath, language);
            foreach (JsonElement sample in samples.EnumerateArray())
            {
                string logicalKey =
                    sample.GetProperty("logicalKey").GetString()!;
                string expectedValue =
                    sample.GetProperty("expected")
                        .GetProperty(language)
                        .GetString()!;

                MrtResourceLookupResult result =
                    provider.LookupRaw(logicalKey);

                WriteRawResult(
                    output,
                    language,
                    sample.GetProperty("sample").GetString()!,
                    result);
                Assert.Equal(MrtResourceLookupState.Found, result.State);
                Assert.Equal(logicalKey, result.LogicalKey);
                Assert.Equal(expectedValue, result.Value);
                Assert.Null(result.ErrorType);
                Assert.Null(result.ErrorHResult);
            }

            MrtResourceLookupResult missing = provider.LookupRaw(
                "DiagnosticsProbeIntentionallyMissing");
            WriteRawResult(
                output,
                language,
                "intentionalMissing",
                missing);
            Assert.Equal(MrtResourceLookupState.Missing, missing.State);
            Assert.Null(missing.Value);
        }
    }

    private static void WriteRawResult(
        ITestOutputHelper output,
        string requestedLanguage,
        string sample,
        MrtResourceLookupResult result)
    {
        output.WriteLine(JsonSerializer.Serialize(new
        {
            kind = "mrtRawLookup",
            requestedLanguage,
            effectiveLanguage = "Unknown",
            sample,
            result.LogicalKey,
            result.LookupPath,
            state = result.State.ToString(),
            result.Value,
            result.ErrorType,
            result.ErrorHResult
        }));
    }
}
