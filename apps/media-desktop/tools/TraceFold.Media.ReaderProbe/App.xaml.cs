using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TraceFold.Media.ReaderProbe;

public partial class App : Microsoft.UI.Xaml.Application
{
    private Window? window;
    public App() => InitializeComponent();
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        string[] commandLine = Environment.GetCommandLineArgs().Skip(1).ToArray();
        if (StaticAssetPackageCheck.IsRequested(commandLine))
        {
            Environment.Exit(StaticAssetPackageCheck.Run(commandLine));
            return;
        }

        try { window = new MainWindow(ProbePaths.Parse(Environment.GetCommandLineArgs().Skip(1).ToArray())); }
        catch (Exception ex)
        {
            window = new Window { Title = "ReaderProbe — input rejected", Content = new TextBlock
                { Text = ex.Message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(24) } };
        }
        window.Activate();
    }
}
