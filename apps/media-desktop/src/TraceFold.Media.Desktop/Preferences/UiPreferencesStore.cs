using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Preferences;

namespace TraceFold.Media.Desktop.Preferences;

public enum UiPreferencesLoadState
{
    Loaded,
    Missing,
    Invalid,
    Unreadable
}

public sealed record UiPreferencesLoadResult(
    UiPreferencesDocument Preferences,
    UiPreferencesLoadState State,
    byte[]? OriginalBytes,
    string? ErrorCode);

public sealed record UiPreferencesSaveResult(
    bool Persisted,
    string? ErrorCode);

public interface IUiPreferencesStore
{
    string FilePath { get; }

    Task<UiPreferencesLoadResult> LoadAsync(
        CancellationToken cancellationToken);

    Task<UiPreferencesSaveResult> SaveAsync(
        UiPreferencesDocument document,
        CancellationToken cancellationToken);
}

public sealed class FileUiPreferencesStore(
    AppDataPaths paths,
    TimeProvider? timeProvider = null) : IUiPreferencesStore
{
    private const long MaximumFileBytes = 64 * 1024;

    private readonly TimeProvider _timeProvider =
        timeProvider ?? TimeProvider.System;

    public string FilePath { get; } = Path.Combine(
        paths.RootDirectory,
        UiPreferencesContract.RelativeFileName);

    public async Task<UiPreferencesLoadResult> LoadAsync(
        CancellationToken cancellationToken)
    {
        byte[] bytes;
        try
        {
            await using var stream = new FileStream(
                FilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length > MaximumFileBytes)
            {
                return new UiPreferencesLoadResult(
                    CreateDefault(),
                    UiPreferencesLoadState.Invalid,
                    null,
                    "ui_preferences.too_large");
            }

            var buffer = new byte[MaximumFileBytes + 1];
            int total = 0;
            while (total < buffer.Length)
            {
                int read = await stream.ReadAsync(
                    buffer.AsMemory(total, buffer.Length - total),
                    cancellationToken);
                if (read == 0)
                {
                    break;
                }

                total += read;
            }

            if (total > MaximumFileBytes)
            {
                return new UiPreferencesLoadResult(
                    CreateDefault(),
                    UiPreferencesLoadState.Invalid,
                    null,
                    "ui_preferences.too_large");
            }

            bytes = buffer[..total];
        }
        catch (Exception exception)
            when (exception is FileNotFoundException
                or DirectoryNotFoundException)
        {
            return new UiPreferencesLoadResult(
                CreateDefault(),
                UiPreferencesLoadState.Missing,
                null,
                "ui_preferences.missing");
        }
        catch (Exception exception)
            when (exception is IOException
                or UnauthorizedAccessException)
        {
            return new UiPreferencesLoadResult(
                CreateDefault(),
                UiPreferencesLoadState.Unreadable,
                null,
                "ui_preferences.unreadable");
        }

        try
        {
            return new UiPreferencesLoadResult(
                UiPreferencesDocumentCodec.Deserialize(bytes),
                UiPreferencesLoadState.Loaded,
                bytes,
                null);
        }
        catch (InvalidDataException exception)
        {
            return new UiPreferencesLoadResult(
                CreateDefault(),
                UiPreferencesLoadState.Invalid,
                bytes,
                exception.Message);
        }
    }

    public async Task<UiPreferencesSaveResult> SaveAsync(
        UiPreferencesDocument document,
        CancellationToken cancellationToken)
    {
        UiPreferencesLoadResult existing =
            await LoadAsync(cancellationToken);
        if (existing.State is UiPreferencesLoadState.Invalid
            or UiPreferencesLoadState.Unreadable)
        {
            return new UiPreferencesSaveResult(
                false,
                "ui_preferences.overwrite_refused");
        }

        byte[] bytes;
        try
        {
            bytes = UiPreferencesDocumentCodec.Serialize(document);
        }
        catch (InvalidDataException exception)
        {
            return new UiPreferencesSaveResult(false, exception.Message);
        }

        string? temporaryPath = null;
        try
        {
            string? directory = Path.GetDirectoryName(FilePath);
            if (string.IsNullOrEmpty(directory))
            {
                return new UiPreferencesSaveResult(
                    false,
                    "ui_preferences.write_failed");
            }

            Directory.CreateDirectory(directory);
            temporaryPath = Path.Combine(
                directory,
                $".{UiPreferencesContract.RelativeFileName}."
                + $"{Guid.NewGuid():N}.tmp");
            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(bytes, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            UiPreferencesLoadResult current =
                await LoadAsync(cancellationToken);
            if (current.State is UiPreferencesLoadState.Invalid
                or UiPreferencesLoadState.Unreadable)
            {
                return new UiPreferencesSaveResult(
                    false,
                    "ui_preferences.overwrite_refused");
            }

            File.Move(temporaryPath, FilePath, overwrite: true);
            temporaryPath = null;
            return new UiPreferencesSaveResult(true, null);
        }
        catch (Exception exception)
            when (exception is IOException
                or UnauthorizedAccessException)
        {
            return new UiPreferencesSaveResult(
                false,
                "ui_preferences.write_failed");
        }
        finally
        {
            if (temporaryPath is not null)
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception exception)
                    when (exception is IOException
                        or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    private UiPreferencesDocument CreateDefault() =>
        new(
            UiPreferencesSchema.Version,
            UiPreferencesLanguage.System,
            UiPreferencesAppearance.System,
            _timeProvider.GetUtcNow());
}
