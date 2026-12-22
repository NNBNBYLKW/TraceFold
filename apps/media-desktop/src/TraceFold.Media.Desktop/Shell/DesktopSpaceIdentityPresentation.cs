using System.Globalization;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Shell;

/// <summary>
/// Projects the Host-bound space identity for the window and shell header.
/// It never discovers an identity from paths, the process name or the catalog.
/// </summary>
public sealed class DesktopSpaceIdentityPresentation
{
    private const int ShortIdLength = 8;
    private readonly SpaceId _spaceId;

    public DesktopSpaceIdentityPresentation(
        DesktopSpaceIdentity identity,
        IUiStringProvider strings)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(strings);

        SpaceContext? managed = identity.ManagedContext;
        _spaceId = managed?.SpaceId ?? default;
        if (managed is null)
        {
            DisplayName = strings.Get(UiTextKey.DataSpacesLegacyName);
            FullSpaceId = strings.Get(UiTextKey.DataSpacesUnassigned);
            ShortSpaceId = FullSpaceId;
            SpaceIdLabel = FullSpaceId;
            IsManaged = false;
        }
        else
        {
            DisplayName = managed.Descriptor.DisplayName;
            FullSpaceId = managed.SpaceId.ToString();
            ShortSpaceId = string.Concat(
                "…",
                FullSpaceId.AsSpan(FullSpaceId.Length - ShortIdLength)
                    .ToString()
                    .ToUpperInvariant());
            SpaceIdLabel = string.Format(
                CultureInfo.CurrentCulture,
                strings.Get(UiTextKey.ShellSpaceIdentityShortIdFormat),
                ShortSpaceId);
            IsManaged = true;
        }

        AccessibleName = string.Format(
            CultureInfo.CurrentCulture,
            strings.Get(UiTextKey.ShellSpaceIdentityAccessibleNameFormat),
            DisplayName,
            FullSpaceId);
        IdAccessibleName = string.Format(
            CultureInfo.CurrentCulture,
            strings.Get(UiTextKey.ShellSpaceIdentityIdAccessibleNameFormat),
            FullSpaceId);
        WindowTitle = string.Format(
            CultureInfo.CurrentCulture,
            strings.Get(UiTextKey.ShellSpaceIdentityWindowTitleFormat),
            strings.Get(UiTextKey.WindowTitle),
            DisplayName,
            ShortSpaceId);
    }

    public string DisplayName { get; }

    public string ShortSpaceId { get; }

    public string SpaceIdLabel { get; }

    public string FullSpaceId { get; }

    public string AccessibleName { get; }

    public string IdAccessibleName { get; }

    public string WindowTitle { get; }

    public bool IsManaged { get; }

    public bool MatchesSpace(SpaceId spaceId) => spaceId == _spaceId;
}
