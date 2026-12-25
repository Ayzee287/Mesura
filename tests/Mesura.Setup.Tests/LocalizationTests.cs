using System.Text.Json;
using System.Text.RegularExpressions;
using Mesura.Core.Apps;
using Mesura.Core.Profiles;
using Mesura.Core.Windows;

namespace Mesura.Setup.Tests;

/// <summary>
/// The app's string tables (src/Mesura.App/Localization) stay complete and consistent: every English key has its
/// Russian form, placeholders match, counted phrases have every plural form, and every built-in catalog entry and
/// preset has its Russian text, with the same number of steps. The files are read from the source tree.
/// </summary>
public sealed partial class LocalizationTests
{
    private static readonly string Folder = Path.Combine(RepoRoot(), "src", "Mesura.App", "Localization");

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Mesura.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("The repository root (Mesura.slnx) wasn't found above the test folder.");
    }

    private static readonly JsonSerializerOptions Options = new() { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private static Dictionary<string, string> Strings(string language) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(Folder, $"{language}.json")), Options)!;

    [Fact]
    public void Loc_reads_its_files_with_options_that_exist_when_the_instance_is_built()
    {
        // 0.4.0-rc1 failed to start on a Russian Windows because the options (comments allowed) were a static field declared after the static instance,
        // so they were still null while the first language was loaded. Options are now created on demand; a static field of that type must not return.
        var source = File.ReadAllText(Path.Combine(Folder, "Loc.cs"));
        Assert.DoesNotContain("static readonly JsonSerializerOptions", source, StringComparison.Ordinal);
        Assert.Contains("_options ??= new()", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_language_file_is_readable_json_with_comments_allowed()
    {
        foreach (var file in Directory.GetFiles(Folder, "*.json"))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            Assert.Equal(JsonValueKind.Object, document.RootElement.ValueKind);
        }
    }

    [Theory]
    [InlineData(PlanReason.AdapterNonePrefix + "ethernet")]
    [InlineData(PlanReason.AdapterNonePrefix + "wifi")]
    [InlineData(PlanReason.AdapterNonePrefix + "any")]
    [InlineData(PlanReason.AdapterMakerPrefix + "ethernet")]
    [InlineData(PlanReason.AdapterMakerPrefix + "wifi")]
    [InlineData(PlanReason.AdapterMakerPrefix + "any")]
    [InlineData(PlanReason.AdapterDriver)]
    [InlineData(PlanReason.GpuNone)]
    [InlineData(PlanReason.GpuDriver)]
    [InlineData(PlanReason.GpuRoleNotGaming)]
    [InlineData(PlanReason.GpuRoleUnknown)]
    [InlineData(PlanReason.GpuLevelUnreadable)]
    public void Every_reason_for_a_setting_that_is_not_here_has_words_in_both_languages(string code)
    {
        // The words are looked up by a key built from the code, which the "every key the app names" test cannot see.
        var key = PlanReason.AdapterReasonKey(code);
        Assert.NotNull(key);
        foreach (var language in new[] { "en", "ru" })
        {
            Assert.True(Strings(language).TryGetValue(key!, out var text) && text.Length > 0, $"{language}: {key}");
        }
    }

    [Fact]
    public void The_network_presets_listed_as_one_group_are_exactly_the_per_maker_collection()
    {
        // The window groups the entries whose id starts with network.preset- (SettingRow.InFamily); the catalog's own collection of them must be the same five.
        var catalog = WindowsCatalog.Default;
        var byPrefix = catalog.Operations.Where(o => o.Id.StartsWith("network.preset-", StringComparison.Ordinal)).Select(o => o.Id).Order().ToList();
        var collection = catalog.Presets.Single(p => p.Id == "network-adapter-makers").OperationIds.Order().ToList();
        Assert.Equal(5, byPrefix.Count);
        Assert.Equal(collection, byPrefix);
        Assert.Contains("\"network.preset-\"", File.ReadAllText(Path.Combine(RepoRoot(), "src", "Mesura.App", "WindowsStateModel.cs")), StringComparison.Ordinal);
        foreach (var language in new[] { "en", "ru" })
        {
            Assert.True(Strings(language).ContainsKey("Family.NetworkPresets") && Strings(language).ContainsKey("Family.Fit"), language);
        }
    }

    private static readonly string[] PluralForms = [".one", ".few", ".many", ".other"];

    /// <summary>A key with its plural suffix removed.</summary>
    private static string Base(string key) => PluralForms.FirstOrDefault(key.EndsWith) is { } form ? key[..^form.Length] : key;

    private static IEnumerable<string> Placeholders(string text) =>
        Placeholder().Matches(text).Select(m => m.Groups[1].Value).Distinct().Order(StringComparer.Ordinal);

    [Fact]
    public void Every_english_string_has_a_russian_one_with_the_same_placeholders()
    {
        var en = Strings("en");
        var ru = Strings("ru");

        foreach (var (key, text) in en.Where(e => !PluralForms.Any(e.Key.EndsWith)))
        {
            Assert.True(ru.ContainsKey(key), $"ru.json lacks '{key}'");
            Assert.Equal(Placeholders(text), Placeholders(ru[key]));
        }

        Assert.Empty(ru.Keys.Select(Base).Except(en.Keys.Select(Base)));
    }

    [Fact]
    public void Counted_phrases_have_every_plural_form()
    {
        var en = Strings("en");
        var ru = Strings("ru");
        foreach (var counted in en.Keys.Where(k => PluralForms.Any(k.EndsWith)).Select(Base).Distinct())
        {
            Assert.True(en.ContainsKey(counted + ".one") && en.ContainsKey(counted + ".other"), $"en.json lacks a form of '{counted}'");
            foreach (var form in new[] { ".one", ".few", ".many" })
            {
                Assert.True(ru.ContainsKey(counted + form), $"ru.json lacks '{counted}{form}'");
                Assert.Contains("{0}", ru[counted + form], StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void An_entry_that_removes_an_app_starts_with_the_words_the_restore_page_takes_off_to_name_the_app()
    {
        // Backups names the app itself ("Weather"), taken from the entry that removes it ("Remove Weather").
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, "catalog-ru.json")),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var russian = doc.RootElement.GetProperty("operations");
        foreach (var operation in WindowsCatalog.Default.Operations.Where(o => o.AppxSettings.Count > 0))
        {
            Assert.StartsWith(Strings("en")["Profiles.RemovePrefix"], operation.Name, StringComparison.Ordinal);
            Assert.StartsWith(Strings("ru")["Profiles.RemovePrefix"], russian.GetProperty(operation.Id).GetProperty("name").GetString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Every_catalog_entry_preset_and_category_has_its_russian_text()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, "catalog-ru.json")),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var operations = doc.RootElement.GetProperty("operations");
        var presets = doc.RootElement.GetProperty("presets");
        var categories = doc.RootElement.GetProperty("categories");

        foreach (var op in WindowsCatalog.Default.Operations)
        {
            Assert.True(operations.TryGetProperty(op.Id, out var text), $"catalog-ru.json lacks '{op.Id}'");
            Assert.True(text.TryGetProperty("name", out _) && text.TryGetProperty("summary", out _) && text.TryGetProperty("description", out _),
                $"'{op.Id}' lacks its name, summary or description");
            Assert.Equal(op.Limitations.Length > 0, text.TryGetProperty("limitations", out _));
            Assert.Equal(op.Manual?.Steps.Count ?? 0, text.TryGetProperty("steps", out var steps) ? steps.GetArrayLength() : 0);
            Assert.True(categories.TryGetProperty(op.Category, out _), $"catalog-ru.json lacks the category '{op.Category}'");
        }

        foreach (var preset in WindowsCatalog.Default.Presets)
        {
            Assert.True(presets.TryGetProperty(preset.Id, out _), $"catalog-ru.json lacks the preset '{preset.Id}'");
        }

        foreach (var category in AppCatalog.Default.Packages.Where(p => p.Listed).Select(p => p.Category).Distinct())
        {
            Assert.True(categories.TryGetProperty(category, out _), $"catalog-ru.json lacks the app category '{category}'");
        }

        var settings = doc.RootElement.GetProperty("configSettings");
        var exclusions = doc.RootElement.GetProperty("configExclusions");
        foreach (var port in Mesura.Core.Config.ConfigCatalog.All)
        {
            Assert.All(port.Settings, s => Assert.True(settings.TryGetProperty(s.Id, out _), $"catalog-ru.json lacks the app setting '{s.Id}'"));
            Assert.All(port.Exclusions, x => Assert.True(exclusions.TryGetProperty(x.Name, out _), $"catalog-ru.json lacks the exclusion '{x.Name}'"));
        }
    }

    /// <summary>
    /// The profile definitions (0.6): every group has its Russian name and summary, every operation of a profile its Russian reason (and none is left over),
    /// and the words the plan uses for why an entry isn't applied (reason codes, the hardware an entry is for, the kinds of PC) exist in both languages.
    /// </summary>
    [Fact]
    public void Profile_groups_reasons_and_plan_words_have_both_languages()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, "catalog-ru.json")),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var texts = doc.RootElement.GetProperty("profiles");
        var groups = texts.GetProperty("groups");
        var reasons = texts.GetProperty("reasons");

        // 1.0 P6: with the entries the build holds back (the Graphics entries until their hardware check), which need their Russian reason as much as the released ones.
        var profiles = OptimizationProfiles.Full;

        foreach (var group in profiles.Groups)
        {
            Assert.True(groups.TryGetProperty(group.Id, out var text) && text.TryGetProperty("name", out _) && text.TryGetProperty("summary", out _), $"no Russian text for the group '{group.Id}'");
        }

        var used = profiles.Profiles.SelectMany(p => p.Entries).Select(e => e.OperationId).ToHashSet();
        foreach (var id in used)
        {
            Assert.True(reasons.TryGetProperty(id, out var reason) && reason.GetString()!.Length > 0, $"no Russian reason for '{id}'");
        }

        Assert.All(reasons.EnumerateObject().Select(p => p.Name), name => Assert.Contains(name, used)); // no reason left over for an entry no profile has

        string[] words =
        [
            "Reason.Build", "Reason.Battery", "Reason.ModernStandby", "Reason.Edition", "Reason.Memory", "Reason.Hybrid", "Reason.Unsupported", "Reason.Absent", "Reason.Blocked",
            "Plan.Reason.not-in-catalog", "Plan.Reason.unread", "Plan.Reason.not-applicable", "Plan.Reason.covered", "Plan.Reason.hardware", "Plan.Reason.hardware-unread",
            "Plan.Reason.form", "Plan.Reason.form-unread", "Plan.Form.Desktop", "Plan.Form.Compact", "Plan.Form.Portable", "Plan.Group.Applied", "Plan.Group.Off", "Plan.Group.Optional",
            "Plan.Group.Switch", "Plan.Cost", "Plan.CoveredLine",
            .. HardwareCondition.CpuValues.Select(v => "Plan.Hw.cpu." + v), .. HardwareCondition.GpuValues.Select(v => "Plan.Hw.gpu." + v),
            .. HardwareCondition.DiskValues.Select(v => "Plan.Hw.disk." + v), .. HardwareCondition.NetworkValues.Select(v => "Plan.Hw.network." + v),
        ];
        foreach (var language in new[] { "en", "ru" })
        {
            var strings = Strings(language);
            Assert.All(words, key => Assert.True(strings.ContainsKey(key), $"{language}.json lacks '{key}'"));
        }

        // Every kind of unsupported or can't-tell reason the planner can give has words.
        foreach (var field in new[] { "disk.nvme", "gpu.nvidia", "cpu.hybrid", "network.wifi" })
        {
            Assert.True(Strings("en").ContainsKey("Plan.Hw." + field), field);
        }
    }

    /// <summary>
    /// Every key the app names in its source (<c>Loc.Get</c>, <c>Loc.Format</c>, <c>Loc.Plural</c>, <c>{l:T …}</c>) is in
    /// en.json: a missing key would show as the key itself. Keys built at run time are checked by their own tests.
    /// </summary>
    [Fact]
    public void Every_key_the_app_names_exists()
    {
        var en = Strings("en");
        var app = Path.Combine(RepoRoot(), "src", "Mesura.App");
        var missing = new List<string>();
        foreach (var file in Directory.EnumerateFiles(app, "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".xaml", StringComparison.Ordinal))
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            var text = File.ReadAllText(file);
            foreach (Match m in UsedKey().Matches(text))
            {
                var (kind, key) = (m.Groups["kind"].Value, m.Groups["key"].Value);
                var present = kind == "Plural" ? en.ContainsKey(key + ".one") && en.ContainsKey(key + ".other") : en.ContainsKey(key);
                if (!present && key != "Key")
                {
                    missing.Add($"{Path.GetFileName(file)}: {key}");
                }
            }
        }

        Assert.Empty(missing);
    }

    /// <summary>
    /// The keys the BIOS &amp; Firmware page builds at run time: one observation per key the analyzer can give, a status, a certainty, a risk and a change
    /// per kind, each in both languages.
    /// </summary>
    [Fact]
    public void Keys_built_from_the_firmware_analysis_exist_in_both_languages()
    {
        var analyzer = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Mesura.Core", "Firmware", "FirmwareAnalyzer.cs"));
        var observations = Regex.Matches(analyzer, "\"((?:memory|rebar|bios|boot|sb|tpm|virt|boost|pcie)\\.[a-z0-9-]+|unreadable)\"").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.True(observations.Count > 25, "the scan found too few observation keys: " + observations.Count);
        var snapshot = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Mesura.Core", "Firmware", "FirmwareSnapshot.cs"));
        var changes = Regex.Matches(snapshot, "(?:Text|Flag|Number)\\(\"([a-z.-]+)\"").Select(m => m.Groups[1].Value).Append("microcode").Distinct().ToList();
        Assert.True(changes.Count >= 8, "the scan found too few change keys: " + changes.Count);

        var keys = observations.Select(k => "Firmware.Obs." + k)
            .Concat(changes.Select(k => "Firmware.Change." + k))
            .Concat(Enum.GetNames<Mesura.Core.Firmware.FirmwareStatus>().Select(n => "Firmware.Status." + n))
            .Concat(Enum.GetNames<Mesura.Core.Firmware.FirmwareCertainty>().Select(n => "Firmware.Certainty." + n))
            .Concat(Enum.GetNames<Mesura.Core.Firmware.FirmwareRisk>().Select(n => "Firmware.Risk." + n));
        foreach (var lang in new[] { "en", "ru" })
        {
            var strings = Strings(lang);
            Assert.All(keys, key => Assert.True(strings.ContainsKey(key), $"{lang}.json lacks {key}"));
        }
    }

    /// <summary>The keys built at run time from the setup's and NVIDIA's own values all exist.</summary>
    [Fact]
    public void Keys_built_from_setup_and_nvidia_values_exist()
    {
        var en = Strings("en");
        var ru = Strings("ru");
        var keys = Enum.GetNames<Mesura.Core.Setup.StepKind>().Select(k => $"Setup.Step.{k}")
            .Concat(Enum.GetNames<Mesura.Core.Setup.StepState>().Select(s => $"Setup.State.{s}"))
            .Append("Setup.State.Running")
            .Concat(Mesura.Core.Nvidia.NvidiaComponents.All.Select(c => $"Nvidia.Rule.{c.Id}"))
            .Concat(Mesura.Core.Nvidia.NvidiaTweaks.All.Select(t => $"Nvidia.Tweak.{t.Id}"))
            .Concat(new uint[] { 0xC004F074, 0xC004C008, 0xC004C003, 0xC004F050, 0xC004C020, 0xC004F014, 0xC004F00F, 0x8007232B, 0x80070005,
                    0xC004F009, 0x803F7001, 0xC004C060, 0xC004E016, 0x80072F8F, 0x12345678 }
                .SelectMany(code => new[] { Mesura.Core.Licensing.ActivationErrors.Key(code, true), Mesura.Core.Licensing.ActivationErrors.Key(code, false) }));
        Assert.All(keys, key => Assert.True(en.ContainsKey(key) && ru.ContainsKey(key), $"'{key}' is missing"));
    }

    /// <summary>
    /// The keys the quality pass builds at run time (2026-10-24): every status word a setting can show, every impact,
    /// benefit and risk level, the follow-up for each kind of failed Windows step, every winget failure code Mesura
    /// knows, both settings sources' states on Configurations and each way a profile is remembered.
    /// </summary>
    [Fact]
    public void Keys_built_from_status_risk_benefit_and_failure_values_exist()
    {
        var en = Strings("en");
        var ru = Strings("ru");
        var keys = Enum.GetNames<OperationState>().Concat(new[] { "Checking", "AppliedNow", "Failed", "NeedsAdmin" }).Select(s => $"State.{s}")
            .Concat(Enum.GetNames<OperationImpact>().Select(i => $"Impact.{i}"))
            .Concat(Enum.GetNames<OperationBenefit>().Select(b => $"Benefit.{b}"))
            .Concat(new[] { "Low", "Moderate", "High" }.Select(r => $"Risk.{r}"))
            .Concat(new[] { WindowsOpStatus.Failed, WindowsOpStatus.Unknown, WindowsOpStatus.Blocked }.Select(s => $"FollowUp.Step{s}"))
            .Concat(Enum.GetNames<WindowsOpStatus>().Select(s => $"Step.{s}"))
            .Concat(Enum.GetNames<InstallStatus>().Select(s => $"Install.{s}"))
            .Concat(new[] { "8A150014", "8A150010", "8A150011", "8A150101", "8A150103", "8A150102", "8A150104", "8A150110", "8A150105", "8A150107", "8A15010A", "8A15010F" }
                .Select(code => $"Winget.{code}"))
            .Append("Winget.Other")
            .Concat(new[] { "UserUnknown", "ShellUnreachable", "OtherAccount", "Other" }.Select(r => $"Winget.Refused.{r}"))
            .Concat(new[] { "Defaults", "Saved" }.SelectMany(s => new[] { "InPlace", "AppliedNow", "Pending", "NotHere" }.Select(state => $"Config.{s}.{state}")))
            .Concat(new[] { "Saved", "Opened", "Restored" }.Select(a => $"Profiles.Recent{a}"))
            .Concat(Enum.GetNames<Mesura.Core.Setup.RunStatus>().Select(s => $"Activity.Status.{s}"))
            // Product quality Phase 1: the cause of a failed Windows step, every install outcome under each verb, every setup step state, the new winget codes.
            .Concat(typeof(WindowsFailure).GetFields().Where(f => f.IsLiteral).Select(f => $"FollowUp.StepFailed.{f.GetRawConstantValue()}"))
            .Concat(Enum.GetNames<InstallStatus>().SelectMany(s => new[] { $"Update.{s}", $"Uninstall.{s}" }))
            .Concat(Enum.GetNames<Mesura.Core.Setup.StepState>().Select(s => $"Setup.State.{s}"))
            .Concat(new[] { "8A150056", "8A150019", "8A150008", "8A150113", "8A150112", "8A150016", "Http404", "Http" }.Select(code => $"Winget.{code}"))
            .Concat(new[] { "Install", "Update", "Uninstall" }.Select(verb => $"FollowUp.{verb}NotConfirmed"))
            .Concat(new[] { "FollowUp.UndoStepFailed", "FollowUp.UndoStepUnknown", "FollowUp.SetupStopped", "FollowUp.SetupStepPartial", "Setup.ResultStoppedByYou",
                "Setup.ResultFinish", "Apps.UninstallResultNotConfirmed" });
        Assert.All(keys, key => Assert.True(en.ContainsKey(key) && ru.ContainsKey(key), $"'{key}' is missing"));
    }

    /// <summary>Every winget code that ends an install as failed has words of its own (not only "winget reported an error").</summary>
    [Fact]
    public void Every_failed_install_code_winget_knows_has_words()
    {
        var en = Strings("en");
        foreach (var code in new uint[] { 0x8A150014, 0x8A150010, 0x8A150011, 0x8A150101, 0x8A150103, 0x8A150102, 0x8A150104, 0x8A150110, 0x8A150105, 0x8A150107, 0x8A15010A, 0x8A15010F })
        {
            var (status, detail) = WingetOutput.DescribeInstall(unchecked((int)code));
            Assert.Equal(InstallStatus.Failed, status);
            Assert.Contains(code.ToString("X8", System.Globalization.CultureInfo.InvariantCulture), detail, StringComparison.OrdinalIgnoreCase);
            Assert.True(en.ContainsKey($"Winget.{code:X8}"), $"Winget.{code:X8}");
        }
    }

    /// <summary>
    /// Optional is "Опциональные" (the owner's word), and a count of cores or threads has all its Russian forms. The rest of the vocabulary is
    /// the one the app had before the 0.5 audit: the owner asked not to redesign it.
    /// </summary>
    [Fact]
    public void The_russian_words_for_the_four_contested_ideas_are_each_used_one_way()
    {
        var ru = Strings("ru");
        Assert.Equal("Опциональные", ru["Recommendation.Optional"]); // the owner's word for it

        Assert.Equal("4 ядра", Ru("System.Cores", 4, ru));
        Assert.Equal("24 потока", Ru("System.Threads", 24, ru));
        Assert.Equal("12 потоков", Ru("System.Threads", 12, ru));
        Assert.Equal("21 ядро", Ru("System.Cores", 21, ru));
        Assert.Equal("11 ядер", Ru("System.Cores", 11, ru));
    }

    /// <summary>The same plural rule as <c>Loc.Plural</c> (one, few, many) applied to a table, so the test needs no running app.</summary>
    private static string Ru(string key, int n, Dictionary<string, string> table)
    {
        var form = n % 10 == 1 && n % 100 != 11 ? "one" : n % 10 is >= 2 and <= 4 && n % 100 is < 12 or > 14 ? "few" : "many";
        return string.Format(System.Globalization.CultureInfo.InvariantCulture, table[$"{key}.{form}"], n);
    }

    [GeneratedRegex(@"Loc\.(?<kind>Get|Format|Plural)\(""(?<key>[A-Za-z0-9_.\-]+)""|\{l:T (?<key>[A-Za-z0-9_.\-]+)\}")]
    private static partial Regex UsedKey();

    [Fact]
    public void The_f0_drift_lock_and_experimental_texts_exist_in_both_languages_for_every_state_and_condition()
    {
        // 1.0 F0: these keys are built from enum values and condition codes, so the used-key scan can't see them.
        var keys = Enum.GetNames<DriftState>().Select(s => $"Drift.{s}")
            .Concat(new[] { ChangeDrift.ConditionSingleDisplay, ChangeDrift.ConditionOnGamingGpu, ChangeDrift.ConditionVrrActive, ChangeDrift.ConditionHighestRefresh, ChangeDrift.ConditionLimitMatches }
                .Select(c => $"Drift.Condition.{c}"))
            .Concat(["Drift.ConditionsUnread", "Drift.Note", "Drift.Failed", "Activity.CheckNow", "Activity.CheckNowHint", "Common.WriteBusy", "Experimental.Notice", "Experimental.Short",
                "Graphics.Validation.Line", "Graphics.Token.DefaultOn", "Reason.TokenDefaultUnknown"])
            .Concat(Enum.GetNames<DriverEvidence>().Where(e => e is not (nameof(DriverEvidence.NotApplicable) or nameof(DriverEvidence.Changed))).Select(e => $"Drift.Driver.{e}"));
        foreach (var language in new[] { "en", "ru" })
        {
            var strings = Strings(language);
            Assert.All(keys, k => Assert.False(string.IsNullOrWhiteSpace(strings.GetValueOrDefault(k)), $"{language}: {k}"));
        }

        Assert.Contains("{0}", Strings("en")["Drift.ConditionsChanged"], StringComparison.Ordinal);
        Assert.Contains("{0}", Strings("en")["Experimental.Notice"], StringComparison.Ordinal);
        Assert.Contains("{1}", Strings("ru")["Drift.LikelyReset"], StringComparison.Ordinal); // both driver versions, in both languages
        Assert.Contains("{0}", Strings("ru")["Drift.Driver.Unchanged"], StringComparison.Ordinal);
    }

    [GeneratedRegex(@"\{(\d+)\}")]
    private static partial Regex Placeholder();
}
