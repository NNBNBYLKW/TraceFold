namespace TraceFold.Media.Desktop.Appearance;

public static class BrandAssetPaths
{
    public const string WindowIconRelativePath =
        "Assets/Brand/tracefold-brand-b.ico";

    public static string ResolveWindowIcon(string baseDirectory) =>
        Path.GetFullPath(
            Path.Combine(
                baseDirectory,
                WindowIconRelativePath.Replace(
                    '/',
                    Path.DirectorySeparatorChar)));
}
