namespace Mesura.Core.Windows;

/// <summary>
/// 1.0 F0 (F0-03): the right to change the PC for one transaction, as the engine sees it. The setup layer's machine-wide lock (<c>SystemWriteLock</c>) hands one out, shared by the window
/// and the command line; a stand-in writer in tests hands out <see cref="WriteLease.Unlocked"/>. A lease that was not acquired carries why, and nothing may be written under it.
/// </summary>
public interface IWriteLease : IDisposable
{
    /// <summary>Whether this transaction may write: the lock is held by it (or by the process that started it, for the window's own command line).</summary>
    bool Acquired { get; }

    /// <summary>Why it wasn't acquired, or what is worth saying about how it was (the previous holder ended without releasing it); <c>null</c> when there is nothing to say.</summary>
    string? Note { get; }
}

/// <summary>The leases that hold no lock: the always-granted one of a writer with no machine-wide lock (tests, models), and a refusal.</summary>
public sealed class WriteLease : IWriteLease
{
    private WriteLease(bool acquired, string? note)
    {
        Acquired = acquired;
        Note = note;
    }

    /// <summary>Granted, holding nothing: what a writer without a machine-wide lock returns.</summary>
    public static IWriteLease Unlocked { get; } = new WriteLease(true, null);

    /// <summary>Refused, with the reason in English.</summary>
    public static IWriteLease Busy(string note) => new WriteLease(false, note);

    public bool Acquired { get; }

    public string? Note { get; }

    public void Dispose()
    {
        // holds nothing
    }

    /// <summary>The start of the detail every refused operation carries, so a caller can tell "refused because another change is running" from any other failure.</summary>
    public const string BusyPrefix = "Not changed: another Mesura change is running on this PC";

    /// <summary>The detail of an operation refused because the lock was busy: nothing was written.</summary>
    public static string BusyDetail(IWriteLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        return $"{BusyPrefix}{(lease.Note is { Length: > 0 } note ? $" ({note})" : string.Empty)}. Nothing was written; try again when it has finished.";
    }

    /// <summary>Whether an outcome's detail says it was refused because another change was running.</summary>
    public static bool IsBusy(string? detail) => detail?.StartsWith(BusyPrefix, StringComparison.Ordinal) == true;
}

/// <summary>1.0 F0 (F0-03): a transaction that wasn't started because another Mesura change holds the machine-wide write lock. Nothing was changed.</summary>
public sealed class WriteBusyException : InvalidOperationException
{
    public WriteBusyException()
    {
    }

    public WriteBusyException(string message)
        : base(message)
    {
    }

    public WriteBusyException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
