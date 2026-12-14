using System.Globalization;
using System.Runtime.CompilerServices;
using Mesura.Core.Windows;
using Mesura.Setup.Windows;

namespace Mesura.Setup.Tests;

/// <summary>
/// 1.0 F0 (F0-03): the other process of the write-lock tests. The test executable starts itself with <see cref="Variable"/> set; then this runs before anything else in the module and ends the
/// process, so the child is a real, separate Mesura process that holds, contends for or dies holding the lock, with the same <see cref="SystemWriteLock"/> code as the product. It never writes
/// anything to the PC: the only thing it takes is a named mutex of the test's own unique name.
/// </summary>
internal static class WriteLockProbe
{
    public const string Variable = "MESURA_TEST_WRITE_LOCK_PROBE";

#pragma warning disable CA2255 // An executable's own module: the probe must run before the test host starts.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void RunIfProbe()
    {
        var spec = Environment.GetEnvironmentVariable(Variable);
        if (string.IsNullOrEmpty(spec))
        {
            return;
        }

        int code;
        try
        {
            code = Run(spec.Split('|'));
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or FormatException or IndexOutOfRangeException)
        {
            Console.WriteLine("error " + e.Message);
            code = 99;
        }

        Console.Out.Flush();
        Environment.Exit(code);
    }

    private static int Run(string[] a)
    {
        var writeLock = new SystemWriteLock(a[1]);
        switch (a[0])
        {
            case "hold":
            {
                // Takes the lock and keeps it until a line arrives on standard input (or the test kills the process).
                var lease = writeLock.TryAcquire(a.Length > 2 ? a[2] : "probe", TimeSpan.Zero);
                Say(lease);
                if (!lease.Acquired)
                {
                    return 1;
                }

                Console.In.ReadLine();
                lease.Dispose();
                Console.WriteLine("released");
                return 0;
            }

            case "try":
            {
                using var lease = writeLock.TryAcquire("probe", TimeSpan.FromMilliseconds(int.Parse(a[2], CultureInfo.InvariantCulture)));
                Say(lease);
                return lease.Acquired ? 0 : 1;
            }

            case "throw":
            {
                // An exception inside the transaction: the lease is let go on the way out, and the process stays alive afterwards.
                try
                {
                    using var lease = writeLock.TryAcquire("probe", TimeSpan.Zero);
                    Say(lease);
                    throw new InvalidOperationException("a failure inside the transaction");
                }
                catch (InvalidOperationException)
                {
                    Console.WriteLine("thrown");
                }

                Console.In.ReadLine();
                return 0;
            }

            case "race":
            {
                // Waits for the starting signal (a file), then asks once without waiting; the winner holds it for a while.
                while (!File.Exists(a[2]))
                {
                    Thread.Sleep(5);
                }

                var lease = writeLock.TryAcquire("race", TimeSpan.Zero);
                Say(lease);
                if (lease.Acquired)
                {
                    Thread.Sleep(int.Parse(a[3], CultureInfo.InvariantCulture));
                    lease.Dispose();
                }

                return 0;
            }

            default:
                Console.WriteLine("error unknown mode " + a[0]);
                return 2;
        }
    }

    private static void Say(IWriteLease lease) => Console.WriteLine((lease.Acquired ? "acquired " : "busy ") + (lease.Note ?? ""));
}
