using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Mesura.Core.Windows;

namespace Mesura.Setup.Windows;

/// <summary>
/// 1.0 F0 (F0-03): the one machine-wide lock every Mesura change takes, in the window and in the command line alike: a Windows apply or undo (journal, write and record), a GPU change made from
/// the command line, and the search for interrupted runs. It is a named mutex in the global namespace, so two sessions of one PC share it too.
/// <list type="bullet">
/// <item>A second writer is refused after a short wait (<see cref="DefaultTimeout"/>), never queued behind a long run and never forced: the lock is not taken from its holder.</item>
/// <item>It is held on a thread of its own, so a transaction may start on one thread and end on another (the window awaits its work).</item>
/// <item>A process that dies while holding it releases it: Windows marks the mutex abandoned and the next writer gets it, with a note (that run's journal is what recovery reads).</item>
/// <item>Within one process it is re-entrant: the window's apply holds it, and the engine's own check inside takes it again without waiting. Serialising the process's own threads is the
/// window's job (one change at a time); this lock is between processes.</item>
/// <item>The window's own command line (started for a GPU write while the window holds the lock) inherits it: the holder publishes a marker under a random token, passes the token to its
/// child in <see cref="InheritVariable"/>, and the child proceeds only while that marker exists. The token is a fresh GUID per holding.</item>
/// <item>Reads never take it.</item>
/// </list>
/// It creates and waits on kernel objects only; it writes nothing to the PC.
/// </summary>
public sealed partial class SystemWriteLock
{
    /// <summary>The lock every Mesura process shares.</summary>
    public const string DefaultName = @"Global\Mesura.SystemWrite";

    /// <summary>The environment variable that hands the holder's token to the window's own command line.</summary>
    public const string InheritVariable = "MESURA_WRITE_LOCK";

    /// <summary>How long a writer waits for another one to finish before it is refused.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(2);

    private static readonly Lazy<SystemWriteLock> SharedLock = new(() => new SystemWriteLock(DefaultName));

    private readonly Lock _gate = new();
    private readonly string _name;
    private Holder? _holder;
    private int _depth;

    /// <param name="name">The mutex name; tests and the lock probe use a name of their own so they never meet a real Mesura run.</param>
    internal SystemWriteLock(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _name = name;
    }

    /// <summary>The lock of every Mesura process.</summary>
    public static SystemWriteLock Shared => SharedLock.Value;

    /// <summary>The token this process's holding is published under, while it holds the lock (handed to its own command line), or <c>null</c>.</summary>
    public string? HolderToken
    {
        get
        {
            lock (_gate)
            {
                return _holder?.Token;
            }
        }
    }

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex TokenPattern();

    /// <summary>
    /// Takes the lock for one transaction, waiting at most <paramref name="timeout"/> for another process to finish. The lease says whether it was acquired; dispose it to release (in a
    /// <c>using</c>, so an exception releases it too).
    /// </summary>
    public IWriteLease TryAcquire(string purpose, TimeSpan? timeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        lock (_gate)
        {
            if (_holder is not null)
            {
                _depth++;
                return new Lease(this, null);
            }

            if (Inherited() is { } parent)
            {
                return parent;
            }

            var holder = Holder.Start(_name, timeout ?? DefaultTimeout);
            if (!holder.Acquired)
            {
                return WriteLease.Busy(holder.Note ?? "another Mesura process holds the write lock");
            }

            _holder = holder;
            _depth = 1;
            return new Lease(this, holder.Note);
        }
    }

    private void Release()
    {
        Holder? done = null;
        lock (_gate)
        {
            if (_depth > 0 && --_depth == 0)
            {
                done = _holder;
                _holder = null;
            }
        }

        done?.Stop();
    }

    /// <summary>The lease of a process started by the holder (the window's own command line): it holds nothing, and is valid only while the holder's marker exists.</summary>
    private IWriteLease? Inherited()
    {
        var token = Environment.GetEnvironmentVariable(InheritVariable);
        if (token is null || !TokenPattern().IsMatch(token))
        {
            return null;
        }

        if (!EventWaitHandle.TryOpenExisting(MarkerName(_name, token), out var marker))
        {
            return null; // a stale or made-up token: this process takes the lock itself
        }

        marker.Dispose();
        return new InheritedLease("held by the Mesura window that started this command");
    }

    private static string MarkerName(string name, string token) => $"{name}.Holder.{token}";

    private sealed class Lease(SystemWriteLock owner, string? note) : IWriteLease
    {
        private int _disposed;

        public bool Acquired => true;

        public string? Note => note;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.Release();
            }
        }
    }

    private sealed class InheritedLease(string note) : IWriteLease
    {
        public bool Acquired => true;

        public string? Note => note;

        public void Dispose()
        {
            // the parent holds the lock and releases it
        }
    }

    /// <summary>The thread that waits for, holds and releases the mutex (a mutex belongs to the thread that took it).</summary>
    private sealed class Holder
    {
        private readonly ManualResetEventSlim _release = new();
        private readonly ManualResetEventSlim _ready = new();
        private Thread? _thread;

        public bool Acquired { get; private set; }

        public string? Note { get; private set; }

        public string Token { get; } = Guid.NewGuid().ToString("N");

        public static Holder Start(string name, TimeSpan timeout)
        {
            var holder = new Holder();
            holder._thread = new Thread(() => holder.Run(name, timeout)) { IsBackground = true, Name = "Mesura write lock" };
            holder._thread.Start();
            holder._ready.Wait();
            if (!holder.Acquired)
            {
                holder._thread.Join();
            }

            return holder;
        }

        public void Stop()
        {
            _release.Set();
            _thread?.Join(TimeSpan.FromSeconds(10));
        }

        private void Run(string name, TimeSpan timeout)
        {
            Mutex mutex;
            try
            {
                mutex = MutexAcl.Create(false, name, out _, Security());
            }
            catch (UnauthorizedAccessException)
            {
                // It exists, so some process has it open, and this account may not use it (another account's Mesura): treated as busy, never forced.
                Note = "a Mesura process of another Windows account holds the write lock";
                _ready.Set();
                return;
            }
            catch (Exception e) when (e is IOException or WaitHandleCannotBeOpenedException)
            {
                Note = $"the write lock couldn't be opened ({e.Message})";
                _ready.Set();
                return;
            }

            EventWaitHandle? marker = null;
            using (mutex)
            {
                try
                {
                    Acquired = mutex.WaitOne(timeout);
                }
                catch (AbandonedMutexException)
                {
                    // The previous holder ended without releasing it (a crash or a killed process). The mutex is ours now; what that run left is in its journal.
                    Acquired = true;
                    Note = "the previous holder ended without releasing it; an unfinished run is found by the next recovery";
                }

                if (!Acquired)
                {
                    Note = "another Mesura change is still running";
                    _ready.Set();
                    return;
                }

                try
                {
                    try
                    {
                        marker = EventWaitHandleAcl.Create(false, EventResetMode.ManualReset, MarkerName(name, Token), out _, MarkerSecurity());
                    }
                    catch (Exception e) when (e is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
                    {
                        marker = null; // the child then takes the lock itself and is refused: safe, only less convenient
                    }

                    _ready.Set();
                    _release.Wait();
                }
                finally
                {
                    marker?.Dispose();
                    mutex.ReleaseMutex();
                }
            }
        }

        private static MutexSecurity Security()
        {
            var security = new MutexSecurity();
            foreach (var sid in Owners())
            {
                security.AddAccessRule(new MutexAccessRule(sid, MutexRights.FullControl, AccessControlType.Allow));
            }

            return security;
        }

        private static EventWaitHandleSecurity MarkerSecurity()
        {
            var security = new EventWaitHandleSecurity();
            foreach (var sid in Owners())
            {
                security.AddAccessRule(new EventWaitHandleAccessRule(sid, EventWaitHandleRights.FullControl, AccessControlType.Allow));
            }

            return security;
        }

        /// <summary>This account (elevated or not), administrators and the system: the accounts a Mesura change on this PC runs as.</summary>
        private static IEnumerable<SecurityIdentifier> Owners()
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (identity.User is { } user)
            {
                yield return user;
            }

            yield return new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            yield return new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        }
    }
}
