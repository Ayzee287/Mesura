using Mesura.Core.Windows;

namespace Mesura.Core.Tests;

/// <summary>
/// 1.0.0 Stable: the engine refuses an operation that uses a held-back writer (<see cref="WindowsCatalog.HeldBackWriter"/>) before anything is read for it or journaled. The tests of
/// those writers' own steps (tokens, NVIDIA and AMD settings against stand-ins, their journal, recovery, drift and undo) still drive them through the engine: this is the only way to an
/// engine without that check, and it is internal to Core and its tests. Every other test, and every product caller, gets the guarded engine.
/// </summary>
internal static class HeldBackEngine
{
    public static WindowsConfigurator Unguarded(ISystemReader reader, IWindowsWriter writer, WindowsCatalog? trustedCatalog = null) =>
        new(reader, writer, trustedCatalog) { HeldBackWriterCheck = static _ => null };
}
