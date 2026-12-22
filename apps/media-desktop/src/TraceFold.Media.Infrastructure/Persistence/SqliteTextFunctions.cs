namespace TraceFold.Media.Infrastructure.Persistence;

public static class SqliteTextFunctions
{
    public const string InstrFunctionName = "instr";
    public const string CharFunctionName = "char";

    public static long Instr(
        string? value,
        string? search) =>
        throw new InvalidOperationException(
            "SQLite instr is query-only.");

    public static string Char(long codePoint) =>
        throw new InvalidOperationException(
            "SQLite char is query-only.");
}
