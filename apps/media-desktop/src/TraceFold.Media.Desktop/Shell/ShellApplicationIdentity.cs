using System.Runtime.InteropServices;

namespace TraceFold.Media.Desktop.Shell;

public static class ShellApplicationIdentity
{
    public const string ProcessId = "TraceFold.Media.Desktop";

    public static void ApplyAndReport() =>
        ApplyAndReport(
            ProcessId,
            SetCurrentProcessExplicitAppUserModelID,
            WriteReceipt);

    public static void ApplyAndReport(
        string processId,
        Func<string, int> setCurrentProcessExplicitAppUserModelId,
        Action<string>? writeReceipt = null)
    {
        int hResult;
        string status;
        string? exceptionType = null;
        try
        {
            hResult = setCurrentProcessExplicitAppUserModelId(processId);
            status = hResult == 0 ? "applied" : "failed";
        }
        catch (Exception exception)
        {
            hResult = exception.HResult;
            status = "exception";
            exceptionType = exception.GetType().FullName
                ?? exception.GetType().Name;
        }

        if (writeReceipt is null)
        {
            return;
        }

        try
        {
            writeReceipt(FormatReceipt(status, hResult, exceptionType));
        }
        catch
        {
            // Identity diagnostics must not alter the application's startup path.
        }
    }

    private static string FormatReceipt(
        string status,
        int hResult,
        string? exceptionType)
    {
        string exceptionSuffix = exceptionType is null
            ? string.Empty
            : "; exception_type=" + exceptionType;
        return string.Format(
            "TraceFold shell identity: stage=process-aumid; status={0}; hr=0x{1:X8}{2}",
            status,
            unchecked((uint)hResult),
            exceptionSuffix);
    }

    private static void WriteReceipt(string receipt)
    {
        try
        {
            Console.Error.WriteLine(receipt);
        }
        catch
        {
            // The stderr sink is best-effort before the desktop logger exists.
        }
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(
        [MarshalAs(UnmanagedType.LPWStr)] string appId);
}
