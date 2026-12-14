namespace Mesura.Core.Windows;

/// <summary>
/// 1.0 F2 (F2-02, policy 11 §6): NVIDIA's variable-refresh set is undone as a whole (the run, newest change first). When only one of its two halves goes back, because the other was changed since
/// or could not be put back, what is left must be said: V-Sync forced on without the frame limit runs into V-Sync's latency; the limit without V-Sync is a limit Mesura no longer coordinates.
/// </summary>
public static class VrrSetUndo
{
    public const string FrameLimit = "nvidia frame-limit";
    public const string Vsync = "nvidia vsync";

    /// <summary>
    /// The half of the set left in place after an undo of one operation, as its GPU setting name (<see cref="FrameLimit"/> or <see cref="Vsync"/>), or <c>null</c> when the operation's record holds
    /// both halves and both or neither went back (or it is not the set). <paramref name="reverted"/> are the undo's own records (the same setting names).
    /// </summary>
    public static string? HalfLeft(IEnumerable<RecordedChange> recorded, IEnumerable<RecordedChange> reverted)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        ArgumentNullException.ThrowIfNull(reverted);
        static bool Is(RecordedChange c, string name) => c.Kind == ChangeKind.GpuFeature && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase);
        var made = recorded.ToList();
        if (!made.Any(c => Is(c, FrameLimit)) || !made.Any(c => Is(c, Vsync)))
        {
            return null;
        }

        var back = reverted.ToList();
        var limitBack = back.Any(c => Is(c, FrameLimit));
        var vsyncBack = back.Any(c => Is(c, Vsync));
        return limitBack == vsyncBack ? null : limitBack ? Vsync : FrameLimit;
    }

    /// <summary>The warning in English, for the run's record, the command line and logs.</summary>
    public static string English(string halfLeft) => halfLeft == Vsync
        ? "Only the frame limit of the variable-refresh set was put back: V-Sync stays forced on without the limit, so a game faster than the display runs into V-Sync's added latency."
        : "Only V-Sync of the variable-refresh set was put back: the frame limit stays in place without it.";
}
