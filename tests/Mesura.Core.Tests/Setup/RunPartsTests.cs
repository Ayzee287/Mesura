using Mesura.Core.Setup;
using Mesura.Core.Tests.Windows;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.Setup;

/// <summary>
/// A setup of several sittings has one record that starts before the runs made between them. Whoever asks the history what came last has to ask by the time of each change: a setup that was undone
/// and then continued holds again what that undo took back.
/// </summary>
public sealed class RunPartsTests
{
    private static string At(int minute) => $"2026-12-25T10:{minute:00}:00.0000000Z";

    private static RecordedChange Value(string name, string before, string after) =>
        new(ChangeKind.Registry, $@"HKCU\Software\X\{name}", "HKCU", @"Software\X", name, RegistryKind.DWord, before, after);

    private static readonly RecordedChange App = new(ChangeKind.Appx, "Contoso.App", null, null, "Contoso.App", null, "Contoso.App_1.0_x64__abc", "removed");

    private static readonly RecordedChange Token = new(ChangeKind.RegistryToken, "graphics", "HKCU", @"Software\G", "Prefs", RegistryKind.String, "0", "1", Token: "VRROptimizeEnable");

    private static WindowsOpOutcome Step(string operation, WindowsOpStatus status, params RecordedChange[] changes) => new(operation, operation, status, "", Activation.Immediate, changes);

    private static SetupRun Run(string id, string operation, int minute, string? undoOf = null, params WindowsOpOutcome[] steps) =>
        SetupRun.Create(id, operation, null, At(minute), At(minute + 1), [], [], steps, undoOf: undoOf);

    private static RecordedChange Back(RecordedChange c) => c with { Before = c.After, After = c.Before };

    /// <summary>Applied, undone, and applied again when the setup went on.</summary>
    private static List<SetupRun> UndoneAndContinued(RecordedChange change)
    {
        var first = Run("s", "setup", 0, null, Step("op", WindowsOpStatus.Applied, change));
        var undo = Run("u", "windows-revert", 10, "s", Step("op", WindowsOpStatus.Reverted, Back(change)));
        return [first.Then(Run("s", "setup", 20, null, Step("op", WindowsOpStatus.Applied, change))), undo];
    }

    [Fact]
    public void What_a_continued_setup_applied_after_its_undo_is_a_choice_made_here() =>
        Assert.Equal(["op"], ChosenHere.Operations(UndoneAndContinued(Value("A", "0", "1"))));

    [Fact]
    public void What_was_undone_and_not_applied_again_is_none()
    {
        var first = Run("s", "setup", 0, null, Step("op", WindowsOpStatus.Applied, Value("A", "0", "1")));
        var undo = Run("u", "windows-revert", 10, "s", Step("op", WindowsOpStatus.Reverted, Value("A", "1", "0")));
        var continued = first.Then(Run("s", "setup", 20, null, Step("another", WindowsOpStatus.Applied, Value("B", "0", "1"))));

        Assert.Equal(["another"], ChosenHere.Operations([continued, undo]));

        // … and an undo after the last sitting takes that back too.
        var last = Run("v", "windows-revert", 30, "s", Step("another", WindowsOpStatus.Reverted, Value("B", "1", "0")));
        Assert.Empty(ChosenHere.Operations([last, undo, continued]));
    }

    [Fact]
    public void An_app_a_continued_setup_removed_again_is_among_the_removed_ones() =>
        Assert.Equal(["Contoso.App"], ChosenHere.RemovedApps(UndoneAndContinued(App), new FakeWindows()));

    [Fact]
    public void A_graphics_setting_written_again_after_its_undo_is_Mesuras_again()
    {
        var owned = Assert.Single(DriftFindings.Owned(UndoneAndContinued(Token)));

        Assert.Equal("s", owned.Run.Id);
    }

    [Fact]
    public void Between_two_sittings_another_run_comes_between_them()
    {
        var first = Run("s", "setup", 0, null, Step("a", WindowsOpStatus.Applied, Value("A", "0", "1")), Step("seen", WindowsOpStatus.AlreadyApplied));
        var between = Run("r", "windows-apply", 10, null, Step("a", WindowsOpStatus.Applied, Value("A", "1", "2")));
        var continued = first.Then(Run("s", "setup", 20, null, Step("a", WindowsOpStatus.Applied, Value("A", "2", "1"))));

        var parts = RunPart.InOrder([between, continued]);

        Assert.Equal(["s", "s", "r", "s"], parts.Select(p => p.Run.Id));
        Assert.Equal("seen", Assert.Single(parts[0].Steps).OperationId); // what wrote nothing stays with the start
        Assert.Equal(["1", "2", "1"], parts.Skip(1).Select(p => Assert.Single(Assert.Single(p.Steps).Changes).After));
        Assert.Same(continued, parts[3].Run);
    }
}
