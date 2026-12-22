using System.Text;

namespace TraceFold.Media.Infrastructure.Software;

/// <summary>
/// Pure Windows CRT argv quoting. It never invokes a shell and preserves every
/// Unicode code unit supplied by the immutable launch request.
/// </summary>
public static class WindowsSoftwareLaunchCommandLine
{
    public const int MaximumCommandLineCharacters = 32767;

    public static string Build(string applicationPath,
        IReadOnlyList<string> arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationPath);
        ArgumentNullException.ThrowIfNull(arguments);
        if (applicationPath.Contains('\0'))
            throw Invalid(nameof(applicationPath));

        var command = new StringBuilder();
        Append(command, applicationPath);
        foreach (string argument in arguments)
        {
            if (argument is null || argument.Contains('\0'))
                throw Invalid(nameof(arguments));
            command.Append(' ');
            Append(command, argument);
            if (command.Length >= MaximumCommandLineCharacters)
                throw Invalid(nameof(arguments));
        }
        if (command.Length >= MaximumCommandLineCharacters)
            throw Invalid(nameof(arguments));
        return command.ToString();
    }

    public static string Quote(string argument)
    {
        ArgumentNullException.ThrowIfNull(argument);
        if (argument.Contains('\0'))
            throw Invalid(nameof(argument));
        var command = new StringBuilder();
        Append(command, argument);
        if (command.Length >= MaximumCommandLineCharacters)
            throw Invalid(nameof(argument));
        return command.ToString();
    }

    private static void Append(StringBuilder target, string argument)
    {
        bool quote = argument.Length == 0
            || argument.Any(char.IsWhiteSpace)
            || argument.Contains('"');
        if (!quote)
        {
            target.Append(argument);
            return;
        }

        target.Append('"');
        int backslashes = 0;
        foreach (char character in argument)
        {
            if (character == '\\')
            {
                backslashes++;
                continue;
            }
            if (character == '"')
            {
                target.Append('\\', backslashes * 2 + 1);
                target.Append('"');
                backslashes = 0;
                continue;
            }
            target.Append('\\', backslashes);
            backslashes = 0;
            target.Append(character);
        }
        target.Append('\\', backslashes * 2);
        target.Append('"');
    }

    private static ArgumentException Invalid(string parameterName) =>
        new("software.launch.command_line_invalid", parameterName);
}
