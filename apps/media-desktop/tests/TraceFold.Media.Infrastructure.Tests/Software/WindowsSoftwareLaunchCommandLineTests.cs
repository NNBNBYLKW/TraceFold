using TraceFold.Media.Infrastructure.Software;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Software;

/// <summary>
/// Pure Windows CRT command-line vectors. No process is created and no shell,
/// RunAs or process-name lookup is involved.
/// </summary>
public sealed class WindowsSoftwareLaunchCommandLineTests
{
    [Fact]
    public void Empty_argument_list_preserves_application_path()
    {
        Assert.Equal(
            @"C:\Apps\app.exe",
            WindowsSoftwareLaunchCommandLine.Build(
                @"C:\Apps\app.exe",
                []));
        Assert.Equal(
            "\"C:\\Apps\\Trace Fold\\app.exe\"",
            WindowsSoftwareLaunchCommandLine.Build(
                @"C:\Apps\Trace Fold\app.exe",
                []));
    }

    [Fact]
    public void Whitespace_and_quote_arguments_use_windows_crt_quoting()
    {
        Assert.Equal(
            "\"two words\"",
            WindowsSoftwareLaunchCommandLine.Quote("two words"));
        Assert.Equal(
            "\"say \\\"hi\\\"\"",
            WindowsSoftwareLaunchCommandLine.Quote("say \"hi\""));
    }

    [Fact]
    public void Trailing_backslashes_are_preserved_and_doubled_inside_quotes()
    {
        Assert.Equal(
            @"C:\path\",
            WindowsSoftwareLaunchCommandLine.Quote(@"C:\path\"));
        Assert.Equal(
            "\"C:\\Program Files\\\\\"",
            WindowsSoftwareLaunchCommandLine.Quote(@"C:\Program Files\"));
    }

    [Fact]
    public void Unicode_and_empty_arguments_are_preserved_in_order()
    {
        string[] arguments =
        [
            "",
            "two words",
            "say \"hi\"",
            @"C:\Program Files\",
            "caf\u00e9 \u4f60\u597d"
        ];
        string expected = string.Join(
            " ",
            [
                @"C:\Apps\app.exe",
                "\"\"",
                "\"two words\"",
                "\"say \\\"hi\\\"\"",
                "\"C:\\Program Files\\\\\"",
                "\"caf\u00e9 \u4f60\u597d\""
            ]);

        Assert.Equal(
            expected,
            WindowsSoftwareLaunchCommandLine.Build(
                @"C:\Apps\app.exe",
                arguments));
    }

    [Fact]
    public void Null_characters_are_rejected_without_invoking_a_shell()
    {
        Assert.Throws<ArgumentException>(() =>
            WindowsSoftwareLaunchCommandLine.Quote("bad\0argument"));
        Assert.Throws<ArgumentException>(() =>
            WindowsSoftwareLaunchCommandLine.Build(
                @"C:\Apps\app.exe",
                ["ok", "bad\0argument"]));
        Assert.Throws<ArgumentException>(() =>
            WindowsSoftwareLaunchCommandLine.Build(
                "bad\0application.exe",
                []));
    }
}
