using Mesura.Core.Apps;
using Mesura.Core.Setup;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.Windows;

/// <summary>
/// Made-up histories (2026-12-25): setups that run through, are cancelled or are killed and go on later, with other runs of the same settings between their sittings, and then the offered undos pressed in any
/// order. Nobody but Mesura changes anything here, so when nothing is offered any more, or when every offered undo has had its turns, the PC must be as it was before the first run. The histories come from a
/// fixed seed; a failing one is named with its whole story.
/// </summary>
public sealed class AnyOrderUndoTests
{
    private const string Balanced = "381b4222-f694-41f0-9685-ff5bb260df2e";

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Whatever_happened_and_in_whatever_order_it_is_undone_the_pc_ends_as_it_was(int part)
    {
        List<string> wrong = [];
        for (var seed = part * 100_000; seed < (part * 100_000) + 1_500; seed++)
        {
            if (new Story(seed).Play() is { } story)
            {
                wrong.Add($"{seed}: {story}");
            }
        }

        Assert.True(wrong.Count == 0, $"{wrong.Count} of 1500, the shortest: {wrong.OrderBy(w => w.Length).FirstOrDefault()}");
    }

    private sealed class Story
    {
        private static readonly Dictionary<char, WindowsOperation> Operations = new()
        {
            ['p'] = Value("test.p", "One", "1"), ['q'] = Value("test.q", "One", "2"), ['r'] = Value("test.r", "Two", "1"), ['s'] = Value("test.s", "Two", "2"),
            ['M'] = EngineFixtures.Op("power.mesura-maximum-plan"), ['B'] = EngineFixtures.Op("power.mesura-balanced-plan"),
        };

        private readonly Random _random;
        private readonly FakeWindows _pc = new();
        private readonly WindowsConfigurator _engine;
        private readonly List<SetupRun> _history = [];
        private readonly List<string> _told = [];
        private readonly string _before;
        private DateTime _now = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

        public Story(int seed)
        {
            _random = new Random(seed);
            _engine = new WindowsConfigurator(_pc, _pc);
            // What the user had can be a value of its own, the very value one of the operations writes, or nothing.
            foreach (var name in new[] { "One", "Two" })
            {
                if (_random.Next(4) is > 0 and var value)
                {
                    _pc.Registry[$@"HKCU\Software\Test\{name}"] = (RegistryKind.DWord, value == 3 ? "7" : $"{value}");
                }
            }

            _before = State();
            _told.Add(_before.Split(Balanced)[0].Trim());
        }

        private static WindowsOperation Value(string id, string name, string value) =>
            EngineFixtures.Op("explorer.show-extensions") with { Id = id, Name = id, Registry = [new RegistrySetting("HKCU", @"Software\Test", name, RegistryKind.DWord, value)] };

        private string State() => string.Join(' ', _pc.Registry.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => $"{r.Key[^3..]}={r.Value.Value}")) + $" {_pc.Active} {string.Join(',', _pc.Schemes.Order(StringComparer.Ordinal))}";

        /// <summary>The story when it ends wrong.</summary>
        public string? Play()
        {
            var unfinished = new List<(string Id, string Todo)>();
            for (var n = _random.Next(2, 6); n > 0 || unfinished.Count > 0; n--)
            {
                if (unfinished.Count > 0 && (n <= 0 || _random.Next(2) == 0))
                {
                    var (id, todo) = unfinished[0];   // Mesura keeps one unfinished setup
                    unfinished.Clear();
                    Sit(id, todo, unfinished);
                }
                else
                {
                    var plan = string.Concat("pqrsMB".OrderBy(_ => _random.Next()).Take(_random.Next(1, 4)).Where((_, i) => i < 3));
                    plan = plan.Contains('p') ? plan.Replace("q", "", StringComparison.Ordinal) : plan;   // one run never writes a setting two ways
                    plan = plan.Contains('r') ? plan.Replace("s", "", StringComparison.Ordinal) : plan;
                    plan = plan.Contains('M') ? plan.Replace("B", "", StringComparison.Ordinal) : plan;
                    var id = $"{_now.AddHours(1):yyyyMMdd'T'HHmmss'Z'}-setup";
                    if (unfinished.Count > 0)
                    {
                        Record(id, plan, SetupRun.Create);   // a run beside the unfinished setup goes through in one go
                    }
                    else
                    {
                        Sit(id, plan, unfinished);
                    }
                }
            }

            for (var n = _random.Next(0, 9); n > 0; n--)
            {
                var offered = Offered();
                if (offered.Count == 0)
                {
                    break;
                }

                Undo(offered[_random.Next(offered.Count)]);
            }

            var order = _history.Where(r => !UndoHistory.IsUndo(r)).OrderBy(_ => _random.Next()).ToList();
            for (var round = 0; round < 5; round++)
            {
                foreach (var run in order.Where(r => Offered().Contains(r)))
                {
                    Undo(run);
                }

                if (Offered().Count == 0)
                {
                    break;
                }
            }

            return State() == _before ? null : $"{string.Join("; ", _told)} -> {State()}, offered: {string.Join(',', Offered().Select(r => r.Id))}";
        }

        private List<SetupRun> Offered()
        {
            var back = UndoHistory.PutBack(_history);
            return [.. _history.Where(r => !UndoHistory.IsUndo(r) && UndoHistory.CanBePutBack(r) && !back.ContainsKey(r.Id))];
        }

        private void Sit(string id, string todo, List<(string Id, string Todo)> unfinished)
        {
            var how = _random.Next(3);
            var done = how == 0 || todo.Length < 2 ? todo.Length : _random.Next(1, todo.Length);
            var stopped = done < todo.Length;
            var killed = stopped && how == 2;
            Record(id, todo[..done], (runId, operation, _, started, finished, _, _, steps, _, _) =>
            {
                var part = SetupRun.Create(killed ? NextInterruption(runId) : runId, operation, null, started, finished, [], [], steps);
                return killed ? part with { Interrupted = true } : _history.FirstOrDefault(r => r.Id == runId) is { } earlier ? earlier.Then(part) : part;
            });
            if (stopped)
            {
                unfinished.Add((id, todo));   // what is done reads as already applied when the setup goes on
            }
        }

        private string NextInterruption(string id)
        {
            var n = _history.Count(r => r.WasInterrupted && RunJournal.Family(r.Id) == id);
            return id + RunJournal.RecoveredSuffix + (n == 0 ? "" : $"-{n + 1}");
        }

        private delegate SetupRun Recording(string id, string operation, string? profile, string started, string finished, IEnumerable<InstallOutcome> apps, IEnumerable<ConfigImportOutcome> config,
            IEnumerable<WindowsOpOutcome>? windows = null, IEnumerable<SetupStepOutcome>? steps = null, string? undoOf = null);

        private void Record(string id, string plan, Recording recording)
        {
            _now = _now.AddHours(1);
            var steps = _engine.Apply([.. plan.Select(p => Operations[p])], TestContext.Current.CancellationToken);
            var run = recording(id, "setup", null, $"{_now:yyyy-MM-dd'T'HH:mm:ss'Z'}", $"{_now.AddMinutes(1):yyyy-MM-dd'T'HH:mm:ss'Z'}", [], [], steps);
            _history.RemoveAll(r => r.Id == run.Id);
            _history.Add(run);
            _told.Add($"{run.Id[9..11]}{(run.WasInterrupted ? "x" : "")} {plan}");
        }

        private void Undo(SetupRun run)
        {
            _now = _now.AddHours(1);
            var steps = _engine.Revert(run.WindowsSteps, new MemoryJournal(), UndoHistory.Around(run, _history));
            _told.Add($"undo {run.Id[9..11]}{(run.WasInterrupted ? "x" : "")}");
            if (steps.Any(s => s.Status != WindowsOpStatus.RevertSkipped))
            {
                _history.Add(SetupRun.Create($"{_now:yyyyMMdd'T'HHmmss'Z'}-undo", "undo", null, $"{_now:yyyy-MM-dd'T'HH:mm:ss'Z'}", $"{_now.AddMinutes(1):yyyy-MM-dd'T'HH:mm:ss'Z'}", [], [], steps, undoOf: run.Id));
            }
        }
    }
}
