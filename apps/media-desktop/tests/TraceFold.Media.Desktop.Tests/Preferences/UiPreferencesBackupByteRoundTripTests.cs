using System.Security.Cryptography;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Preferences;
using TraceFold.Media.Desktop.Preferences;
using TraceFold.Media.Infrastructure.Backup;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Preferences;

public sealed class UiPreferencesBackupByteRoundTripTests
{
    [Fact]
    public async Task Reading_settings_backup_copy_is_restorable_byte_for_byte()
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            "tracefold-preferences-backup-" + Guid.NewGuid().ToString("N"));
        string source = Path.Combine(root, "source");
        string staging = Path.Combine(root, "staging");
        string restored = Path.Combine(root, "restored");
        try
        {
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(staging);
            var document = new UiPreferencesDocument(
                UiPreferencesSchema.ReadingSettingsVersion,
                UiPreferencesLanguage.SimplifiedChinese,
                UiPreferencesAppearance.Dark,
                new DateTimeOffset(
                    2026,
                    12,
                    6,
                    10,
                    0,
                    0,
                    TimeSpan.Zero),
                new UiPreferencesReadingSettings(
                    22,
                    UiPreferencesReadingColorScheme.Paper));
            byte[] expected = UiPreferencesDocumentCodec.Serialize(document);
            await File.WriteAllBytesAsync(
                Path.Combine(
                    source,
                    UiPreferencesContract.RelativeFileName),
                expected,
                TestContext.Current.CancellationToken);

            UserDataBackupUiPreferencesManifest captured =
                await new UserDataBackupUiPreferencesCapturer().CaptureAsync(
                    source,
                    staging,
                    TestContext.Current.CancellationToken);

            Assert.Equal(
                UserDataBackupUiPreferencesState.Included,
                captured.State);
            Assert.Equal(
                UserDataBackupUiPreferencesValidity.Valid,
                captured.Validity);
            Assert.Equal(expected.LongLength, captured.ByteLength);
            Assert.Equal(
                Convert.ToHexString(SHA256.HashData(expected)),
                captured.Sha256);
            string stagedPath = Path.Combine(
                staging,
                UserDataBackupUiPreferencesStoredPath.RelativePath.Replace(
                    '/',
                    Path.DirectorySeparatorChar));
            Assert.Equal(
                expected,
                await File.ReadAllBytesAsync(
                    stagedPath,
                    TestContext.Current.CancellationToken));

            Directory.CreateDirectory(restored);
            File.Copy(
                stagedPath,
                Path.Combine(
                    restored,
                    UiPreferencesContract.RelativeFileName));
            var store = new FileUiPreferencesStore(new AppDataPaths(
                restored,
                Path.Combine(restored, "media-desktop.db"),
                Path.Combine(restored, "logs"),
                Path.Combine(restored, "work")));
            UiPreferencesLoadResult loaded = await store.LoadAsync(
                TestContext.Current.CancellationToken);

            Assert.Equal(UiPreferencesLoadState.Loaded, loaded.State);
            Assert.Equal(document, loaded.Preferences);
            Assert.Equal(expected, loaded.OriginalBytes);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
