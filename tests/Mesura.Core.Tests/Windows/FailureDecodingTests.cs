using Mesura.Core.Apps;
using Mesura.Core.Setup;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.Windows;

/// <summary>
/// Product quality Phase 1 (MQ-07, MQ-09, MQ-13, D-5): the causes Mesura reads from a tool's failure (PowerShell's error record, winget's exit code) say what
/// the code establishes and no more, keep the original code, and stay bounded; and one verdict over a run's record that the Setup page and Activity share.
/// </summary>
public sealed class FailureDecodingTests
{
    // ---- PowerShell's error record (the adapter script's one error line) --------------------------------------------------------------------------------

    [Fact]
    public void The_error_line_is_found_among_other_output_and_keeps_category_id_hresult_and_message()
    {
        var text = "WARNING: something else\r\nMESURA-ERROR|InvalidArgument|ParameterArgumentValidationError,Set-NetAdapterAdvancedProperty|80070057|The parameter is incorrect.\r\n";

        var error = ToolErrors.Parse(text)!;

        Assert.Equal("InvalidArgument", error.Category);
        Assert.Equal("ParameterArgumentValidationError,Set-NetAdapterAdvancedProperty", error.ErrorId);
        Assert.Equal("80070057", error.HResult);
        Assert.Equal("The parameter is incorrect.", error.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Set-NetAdapterAdvancedProperty : No matching keyword value found.")]
    [InlineData("MESURA-ERROR|only|three")]
    public void Output_without_a_whole_error_line_has_no_error_record(string? text) => Assert.Null(ToolErrors.Parse(text));

    [Theory]
    [InlineData("InvalidArgument", "", WindowsFailure.ValueRefused)]
    [InlineData("InvalidData", "", WindowsFailure.ValueRefused)]
    [InlineData("ObjectNotFound", "NoMatchingKeyword", WindowsFailure.NotSupported)]
    [InlineData("NotImplemented", "", WindowsFailure.NotSupported)]
    [InlineData("PermissionDenied", "", WindowsFailure.AccessDenied)]
    [InlineData("SecurityError", "", WindowsFailure.AccessDenied)]
    [InlineData("OperationTimeout", "", WindowsFailure.TimedOut)]
    [InlineData("NotSpecified", "", WindowsFailure.ToolFailed)]      // "the operation failed" says nothing more: no cause is claimed
    [InlineData("SomethingNew", "", WindowsFailure.ToolFailed)]
    public void A_category_is_classified_only_as_far_as_it_establishes_the_cause(string category, string id, string expected) =>
        Assert.Equal(expected, ToolErrors.Classify(category, id));

    [Fact]
    public void Tool_text_is_kept_on_one_line_and_bounded()
    {
        Assert.Equal("a b c", ToolErrors.Bounded("a\r\n  b\tc  "));
        var longText = ToolErrors.Bounded(new string('x', 5000));
        Assert.Equal(ToolErrors.MaxText, longText.Length);
        Assert.EndsWith("…", longText, StringComparison.Ordinal);
        Assert.Equal("", ToolErrors.Bounded(null));
    }

    [Fact]
    public void A_write_exception_keeps_its_cause_and_shows_windows_own_text_only_when_there_is_some()
    {
        var with = new WindowsWriteException("Windows refused the change.", WindowsFailure.ValueRefused, "The parameter is incorrect.");
        var without = new WindowsWriteException("Windows refused the change.", WindowsFailure.ToolFailed);

        Assert.Equal(WindowsFailure.ValueRefused, with.Failure);
        Assert.Equal("Windows refused the change. Windows said: The parameter is incorrect.", with.WithTechnical);
        Assert.Equal("Windows refused the change.", without.WithTechnical);
        Assert.IsAssignableFrom<InvalidOperationException>(with); // every catch that handled the writer's failures still handles it
    }

    // ---- winget's exit codes -------------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0x80190194u, 404)]
    [InlineData(0x80190193u, 403)]
    [InlineData(0x801901F4u, 500)]
    [InlineData(0x8A150107u, null)]
    [InlineData(0x80072EE7u, null)]
    public void An_http_status_is_read_only_from_facility_0x19(uint code, int? status) => Assert.Equal(status, WingetOutput.HttpStatus(unchecked((int)code)));

    [Theory]
    [InlineData(0x80190194u, "isn't at the address winget's catalog gives")]
    [InlineData(0x80190193u, "refused the download (HTTP 403)")]
    [InlineData(0x801901F4u, "had an error (HTTP 500)")]
    [InlineData(0x80072EE7u, "couldn't be resolved")]
    [InlineData(0x80072EFDu, "No connection to the download server")]
    [InlineData(0x8A150056u, "refuses to run with administrator rights")]
    [InlineData(0x8A150019u, "needs administrator rights")]
    [InlineData(0x8A150008u, "Downloading the installer failed")]
    [InlineData(0x8A150113u, "doesn't support this system")]
    [InlineData(0x8A150112u, "rejected a parameter")]
    [InlineData(0x8A150016u, "More than one package matches")]
    public void A_failure_is_decoded_and_keeps_its_hex_code(uint code, string words)
    {
        var (status, detail) = WingetOutput.DescribeInstall(unchecked((int)code));

        Assert.Equal(InstallStatus.Failed, status);
        Assert.Contains(words, detail, StringComparison.Ordinal);
        Assert.Contains(WingetOutput.FormatExitCode(unchecked((int)code)), detail, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_code_is_a_failure_with_its_code_and_no_invented_reason()
    {
        var (status, detail) = WingetOutput.DescribeInstall(unchecked((int)0x8A15FFFF));

        Assert.Equal(InstallStatus.Failed, status);
        Assert.Equal("winget exited with 0x8A15FFFF.", detail);
        Assert.Equal(WingetFailureKind.Unknown, WingetOutput.Kind(unchecked((int)0x8A15FFFF)));
    }

    [Theory]
    [InlineData(0u, WingetFailureKind.None)]
    [InlineData(0x8A150014u, WingetFailureKind.Package)]
    [InlineData(0x8A150011u, WingetFailureKind.Package)]
    [InlineData(0x80190194u, WingetFailureKind.Download)]
    [InlineData(0x80072EFDu, WingetFailureKind.Download)]
    [InlineData(0x8A150107u, WingetFailureKind.Download)]
    [InlineData(0x8A150056u, WingetFailureKind.Restriction)]
    [InlineData(0x8A15010Fu, WingetFailureKind.Restriction)]
    [InlineData(0x8A150101u, WingetFailureKind.ThisPc)]
    [InlineData(0x8A15010Cu, WingetFailureKind.Cancelled)]
    public void A_code_says_which_kind_of_problem_it_is(uint code, WingetFailureKind kind) => Assert.Equal(kind, WingetOutput.Kind(unchecked((int)code)));

    // ---- one verdict for Setup and Activity ----------------------------------------------------------------------------------------------------------------

    private static SetupRun Setup(IEnumerable<InstallOutcome> apps, params SetupStepOutcome[] steps) =>
        SetupRun.Create("20261215T120000Z-setup", "setup", null, "a", "b", apps, [], [], steps);

    private static SetupStepOutcome Step(StepKind kind, StepState state) => new(kind, state, "");

    [Fact]
    public void The_verdict_ranks_a_problem_over_a_stop_over_a_wait_over_done()
    {
        var failed = new InstallOutcome("brave", "Brave.Brave", InstallStatus.Failed, "x");
        var installed = new InstallOutcome("brave", "Brave.Brave", InstallStatus.Succeeded, "");

        Assert.Equal(RunStatus.Succeeded, RunFollowUp.Status(Setup([installed], Step(StepKind.NvidiaDriver, StepState.Done))));
        Assert.Equal(RunStatus.Incomplete, RunFollowUp.Status(Setup([installed], Step(StepKind.NvidiaDriver, StepState.Waiting))));
        Assert.Equal(RunStatus.Stopped, RunFollowUp.Status(Setup([installed], Step(StepKind.NvidiaDriver, StepState.Stopped), Step(StepKind.NvidiaRestore, StepState.Pending))));
        Assert.Equal(RunStatus.NeedsAttention, RunFollowUp.Status(Setup([failed], Step(StepKind.NvidiaDriver, StepState.Stopped))));
        Assert.Equal(RunStatus.NeedsAttention, RunFollowUp.Status(Setup([installed], Step(StepKind.NvidiaRestore, StepState.Partial))));
    }

    [Fact]
    public void An_install_that_is_not_confirmed_is_something_to_look_at_again_never_done()
    {
        var run = Setup([new InstallOutcome("brave", "Brave.Brave", InstallStatus.NotConfirmed, "winget finished without an error, but Brave isn't found installed afterwards.")]);

        var followUp = Assert.Single(RunFollowUp.For(run, id => id));
        Assert.Equal(FollowUpKind.RunAgain, followUp.Kind);
        Assert.Contains("isn't found installed", followUp.Text, StringComparison.Ordinal);
        Assert.Equal(RunStatus.Incomplete, RunFollowUp.Status(run));
        Assert.False(run.ChangedNothing);
        Assert.False(run.Ok);
    }

    [Fact]
    public void Every_state_has_its_own_word_and_none_of_the_new_ones_reads_as_done()
    {
        Assert.Equal("not confirmed", StepWords.Install(InstallStatus.NotConfirmed));
        Assert.Equal("stopped", StepWords.Run(RunStatus.Stopped));
        Assert.False(Step(StepKind.Apps, StepState.Stopped).Ok);
        Assert.False(Step(StepKind.Apps, StepState.Partial).Ok);
        Assert.True(new SetupStep(StepKind.Apps, [], StepState.Stopped).Finished);
        Assert.True(new SetupStep(StepKind.Apps, [], StepState.Partial).Finished);
    }
}
