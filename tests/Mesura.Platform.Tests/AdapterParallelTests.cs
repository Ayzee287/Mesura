using System.Collections.Concurrent;
using Mesura.Platform.Windows.Collectors;
using Mesura.Platform.Windows.Gpu;
using Mesura.Platform.Windows.Windows;

namespace Mesura.Platform.Tests;

/// <summary>
/// The window reads the graphics adapters for several pages at once and from both kinds of thread. DXCore gives every caller the same objects, so readings that overlapped broke each other
/// (D11-05: "Couldn't read this PC's graphics" on a PC where nothing was wrong). Reads this PC, writes nothing.
/// </summary>
public sealed class AdapterParallelTests
{
    [Fact]
    public void Readings_of_the_adapters_that_overlap_never_break_each_other()
    {
        var failures = new ConcurrentDictionary<string, int>();
        void Note(string what) => failures.AddOrUpdate(what, 1, (_, count) => count + 1);

        var expected = GpuRoleReader.Read().Problems;   // what this PC says when nothing else is reading
        var threads = Enumerable.Range(0, 8).Select(n =>
        {
            var thread = new Thread(() =>
            {
                for (var i = 0; i < 300; i++)
                {
                    try
                    {
                        switch (n / 2)
                        {
                            case 0: _ = GpuScheduling.Read(); break;
                            case 1: GpuRoleReader.Read().Problems.Except(expected).ToList().ForEach(Note); break;
                            default: _ = AdapterCollector.Collect(); break;
                        }
                    }
                    catch (Exception e) when (e is InvalidCastException or System.Runtime.InteropServices.InvalidComObjectException)
                    {
                        Note($"{e.GetType().Name}: {e.Message}");
                    }
                }
            });
            thread.SetApartmentState(n % 2 == 0 ? ApartmentState.STA : ApartmentState.MTA);
            thread.Start();
            return thread;
        }).ToList();
        threads.ForEach(t => t.Join());

        Assert.True(failures.IsEmpty, string.Join("\n", failures.Select(f => $"{f.Value} x {f.Key}")));
    }
}
