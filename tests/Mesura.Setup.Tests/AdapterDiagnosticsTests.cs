using System.Diagnostics;
using Mesura.Core.Windows;
using Mesura.Setup.Windows.Windows;

namespace Mesura.Setup.Tests;

/// <summary>
/// Product quality Phase 1 (MQ-07): what the adapter writer keeps from a PowerShell failure. The decoding is tested on its own; the error line itself is
/// produced by a real Windows PowerShell running a statement that only writes an error (no adapter, setting or file is touched).
/// </summary>
public sealed class AdapterDiagnosticsTests
{
    [Fact]
    public void A_refused_value_keeps_its_class_the_powershell_ids_and_windows_own_message()
    {
        var failure = WindowsWriter.AdapterFailure(1,
            "MESURA-ERROR|InvalidArgument|ParameterArgumentValidationError,Set-NetAdapterAdvancedProperty|80070057|Value 9 is not valid for *ReceiveBuffers.")!;

        Assert.Equal(WindowsFailure.ValueRefused, failure.Failure);
        Assert.Contains("exit code 1", failure.Message, StringComparison.Ordinal);
        Assert.Contains("[InvalidArgument; ParameterArgumentValidationError,Set-NetAdapterAdvancedProperty; 0x80070057]", failure.Message, StringComparison.Ordinal);
        Assert.Equal("Value 9 is not valid for *ReceiveBuffers.", failure.Technical);
    }

    [Theory]
    [InlineData(3, WindowsFailure.AdapterNotBack)]
    [InlineData(4, WindowsFailure.ToolFailed)]
    public void The_scripts_own_exit_codes_have_their_own_meaning(int code, string expected) =>
        Assert.Equal(expected, WindowsWriter.AdapterFailure(code, "")!.Failure);

    [Fact]
    public void A_failure_without_an_error_line_keeps_whatever_the_tool_wrote_and_claims_no_cause()
    {
        var failure = WindowsWriter.AdapterFailure(1, "Something PowerShell printed")!;

        Assert.Equal(WindowsFailure.ToolFailed, failure.Failure);
        Assert.Equal("Something PowerShell printed", failure.Technical);
        Assert.Null(WindowsWriter.AdapterFailure(0, "anything"));
    }

    [Fact]
    public void The_adapter_script_stops_at_the_first_error_and_reports_it_in_the_line_mesura_reads()
    {
        var script = WindowsWriter.AdapterScript("Set-NetAdapterAdvancedProperty -RegistryKeyword '*EEE' -RegistryValue '0' -NoRestart", "{22222222-2222-2222-2222-222222222222}", waitForLink: false);

        Assert.StartsWith("$ErrorActionPreference = 'Stop';", script, StringComparison.Ordinal);
        Assert.Contains("[Console]::Error.WriteLine('MESURA-ERROR|'", script, StringComparison.Ordinal);
        Assert.Contains("if (-not $adapter) { exit 4 }", script, StringComparison.Ordinal);
    }

    /// <summary>The whole path on a real Windows PowerShell: an error raised inside the guard comes out as a line <see cref="ToolErrors.Parse"/> reads, classified.</summary>
    [Fact]
    public async Task A_real_powershell_error_survives_as_category_id_hresult_and_message()
    {
        var script = WindowsWriter.Guarded("Write-Error -Message 'The value | was refused' -Category InvalidArgument -ErrorId 'MesuraTest'");
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script })
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)!;
        var errors = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        await output;

        var failure = WindowsWriter.AdapterFailure(process.ExitCode, ToolErrors.Bounded(await errors))!;
        Assert.Equal(1, process.ExitCode);
        Assert.Equal(WindowsFailure.ValueRefused, failure.Failure);
        Assert.Contains("InvalidArgument; MesuraTest", failure.Message, StringComparison.Ordinal);
        Assert.Equal("The value was refused", failure.Technical); // the line's separator is taken out of the message, never mistaken for a field
    }
}
