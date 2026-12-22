using TraceFold.Media.Desktop.Shell;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Shell;

public sealed class ShellApplicationIdentityTests
{
    [Fact]
    public void Applies_fixed_process_id_once_and_reports_success()
    {
        string? appliedId = null;
        int calls = 0;
        string? receipt = null;

        ShellApplicationIdentity.ApplyAndReport(
            ShellApplicationIdentity.ProcessId,
            id =>
            {
                appliedId = id;
                calls++;
                return 0;
            },
            line => receipt = line);

        Assert.Equal("TraceFold.Media.Desktop", appliedId);
        Assert.Equal(1, calls);
        Assert.Equal(
            "TraceFold shell identity: stage=process-aumid; status=applied; hr=0x00000000",
            receipt);
    }

    [Fact]
    public void Nonzero_hresult_reports_failure_and_allows_continuation()
    {
        int hResult = unchecked((int)0x80070005u);
        string? receipt = null;
        bool continued = false;

        ShellApplicationIdentity.ApplyAndReport(
            ShellApplicationIdentity.ProcessId,
            _ => hResult,
            line => receipt = line);
        continued = true;

        Assert.True(continued);
        Assert.Equal(
            "TraceFold shell identity: stage=process-aumid; status=failed; hr=0x80070005",
            receipt);
    }

    [Fact]
    public void Exception_reports_type_and_hresult_and_allows_continuation()
    {
        var exception = new InvalidOperationException();
        int hResult = exception.HResult;
        string? receipt = null;
        bool continued = false;

        ShellApplicationIdentity.ApplyAndReport(
            ShellApplicationIdentity.ProcessId,
            _ => throw exception,
            line => receipt = line);
        continued = true;

        Assert.True(continued);
        Assert.Equal(
            string.Format(
                "TraceFold shell identity: stage=process-aumid; status=exception; hr=0x{0:X8}; exception_type=System.InvalidOperationException",
                unchecked((uint)hResult)),
            receipt);
    }

    [Fact]
    public void Receipt_exception_is_swallowed_and_allows_continuation()
    {
        bool continued = false;

        ShellApplicationIdentity.ApplyAndReport(
            ShellApplicationIdentity.ProcessId,
            _ => 0,
            _ => throw new IOException("receipt failure"));
        continued = true;

        Assert.True(continued);
    }
}
