using TraceFold.Media.Application.Settings;

namespace TraceFold.Media.Infrastructure.Settings;

/// <summary>A stable settings failure, including when persisted folders are unsafe to consume.</summary>
public sealed class ManagedDirectorySettingsException : InvalidOperationException
{
    public ManagedDirectorySettingsException(SettingsError error)
        : base(error?.Code)
    {
        ArgumentNullException.ThrowIfNull(error);
        Error = error;
    }

    public SettingsError Error { get; }
    public string Code => Error.Code;
}
