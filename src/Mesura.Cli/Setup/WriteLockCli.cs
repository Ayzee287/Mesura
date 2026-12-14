using Mesura.Core.Windows;
using Mesura.Setup.Windows;

namespace Mesura.Cli.Setup;

/// <summary>
/// 1.0 F0 (F0-03): every command that changes the PC takes the machine-wide write lock the window uses too (<see cref="SystemWriteLock"/>), for its whole transaction (recovery, restore
/// point, journal, writes, record). When another Mesura change holds it, the command says so and changes nothing.
/// </summary>
internal static class WriteLockCli
{
    /// <summary>The exit code of a command refused because another Mesura change holds the write lock (the same as any other command that changed nothing and failed).</summary>
    public const int Busy = 1;

    /// <summary>Takes the lock; <c>null</c> (and the reason on standard error) when another change holds it.</summary>
    public static IWriteLease? Enter(string purpose)
    {
        var lease = SystemWriteLock.Shared.TryAcquire(purpose);
        if (lease.Acquired)
        {
            if (lease.Note is { } note && !note.StartsWith("held by the Mesura window", StringComparison.Ordinal))
            {
                Console.Error.WriteLine($"Write lock: {note}.");
            }

            return lease;
        }

        Console.Error.WriteLine(WriteLease.BusyDetail(lease));
        lease.Dispose();
        return null;
    }
}
