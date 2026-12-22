namespace TraceFold.Media.Desktop.Lifecycle;

public sealed class DesktopLaunchContractException(string code)
    : InvalidOperationException(code)
{
    public string Code { get; } = code;
}
