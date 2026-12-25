using System.Runtime.CompilerServices;
using Mesura.Core.Config;
using Mesura.Core.Setup;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Config;

namespace Mesura.Setup.Tests;

/// <summary>
/// The other Mesuras of the run id tests: the test executable started again with <see cref="Variable"/> set. Each waits for the starting signal (a file), then does what a command line does: takes an id
/// for a run that starts in the same second as all the others, imports settings into a file of its own, and records it in the history they share.
/// </summary>
internal static class RunIdProbe
{
    public const string Variable = "MESURA_TEST_RUN_ID_PROBE";

    public static readonly DateTimeOffset Started = new(2026, 12, 25, 9, 0, 0, 400, TimeSpan.Zero);

#pragma warning disable CA2255 // An executable's own module: this must run before the test host starts.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void RunIfProbe()
    {
        if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } spec)
        {
            return;
        }

        int code;
        try
        {
            code = Run(spec.Split('|'));
        }
#pragma warning disable CA1031 // Whatever went wrong is the test's to see.
        catch (Exception e)
#pragma warning restore CA1031
        {
            Console.WriteLine("error " + e.GetType().Name + " " + e.Message.ReplaceLineEndings(" "));
            code = 99;
        }

        Console.Out.Flush();
        Environment.Exit(code);
    }

    public static string Settings(string folder, int number) => Path.Combine(folder, $"discord-{number}.json");

    public static string Before(int number) => $"{{\"BACKGROUND_COLOR\":\"#{number:000000}\",\"mine\":{number}}}";

    public static ConfigPortDefinition Discord => ConfigCatalog.ById("discord")!;

    public static IReadOnlyList<LocatedConfigFile> Locate(string folder, int number) => [new LocatedConfigFile("main", Format.Json, Settings(folder, number), File.Exists(Settings(folder, number)))];

    // folder | number
    private static int Run(string[] a)
    {
        var folder = a[0];
        var number = int.Parse(a[1], System.Globalization.CultureInfo.InvariantCulture);
        Console.WriteLine("ready");
        Console.Out.Flush();
        while (!File.Exists(Path.Combine(folder, "go")))
        {
            Thread.Sleep(1);
        }

        var store = new SetupStore(Path.Combine(folder, "store"));
        var id = store.NewRunId(Started, "config-import");
        var bundle = ConfigBundleFile.Load(ConfigBundleFile.Save(
            [new AppConfigBundle("discord", "Discord", new Dictionary<string, string> { ["discord.backgroundColor"] = $"\"#AAAA{number:00}\"" }, [])], "2026-12-25T00:00:00Z"));
        var outcome = ConfigService.Import(bundle, [Discord], store, id, _ => Locate(folder, number), _ => false).Single();
        store.WriteRunRecord(id, SetupRun.Create(id, "config-import", number.ToString(System.Globalization.CultureInfo.InvariantCulture), SetupRun.Stamp(Started), SetupRun.Stamp(Started), [], [outcome]).ToJson());
        Console.WriteLine($"{id} {outcome.Status} {outcome.Written.Count}");
        return 0;
    }
}
