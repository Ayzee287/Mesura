using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Data;
using System.Windows.Markup;
using Mesura.Core.Config;
using Mesura.Core.Profiles;
using Mesura.Core.Windows;

namespace Mesura.App;

/// <summary>
/// The app's one source of text (redesign 2026-10 §8). Each language is two embedded JSON tables: the interface strings
/// (<c>Localization\{lang}.json</c>, flat keys) and, for a language other than English, the catalog texts
/// (<c>Localization\catalog-{lang}.json</c>: operation names, summaries, descriptions, limitations, steps, presets,
/// categories, app notes and the names of the app settings Mesura carries, by id). English catalog text comes from the catalogs themselves, so an entry with no translation, or one
/// from an edited catalog, shows its English text rather than nothing. XAML binds through <see cref="TExtension"/>, code calls
/// <see cref="Get"/>, <see cref="Format"/> and <see cref="Plural"/>. Registry paths, command lines, winget output and the
/// CLI stay in English. Adding a language is adding its two files and a line in <see cref="Languages"/>.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    /// <summary>The languages the app offers, by code, with their own names.</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> Languages = [("en", "English"), ("ru", "Русский")];

    private Dictionary<string, string> _strings = [];
    private Dictionary<string, string> _english = [];
    private CatalogText _catalog = new();

    private Loc()
    {
        _english = Strings("en");
        Use(DefaultLanguage());
    }

    public static Loc Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after the language changed, so view models can rebuild the text they composed.</summary>
    public event Action? LanguageChanged;

    public string Language { get; private set; } = "en";

    public CultureInfo Culture => CultureInfo.GetCultureInfo(Language == "ru" ? "ru-RU" : "en-GB");

    /// <summary>The interface string for a key; the English one when this language lacks it; the key itself when neither has it.</summary>
    public string this[string key] => _strings.TryGetValue(key, out var text) ? text : _english.TryGetValue(key, out var en) ? en : key;

    public static string Get(string key) => Instance[key];

    /// <summary>
    /// The key of a message that tells the user how to get administrator rights: in a per-user install (where Mesura never elevates) the <c>.PerUser</c> variant,
    /// which says to install for all users instead of "restart as administrator".
    /// </summary>
    public static string AdminKey(string key) => ShellLauncher.ElevationBlockedReason is null ? key : key + ".PerUser";

    public static string Format(string key, params object[] args) => string.Format(Instance.Culture, Instance[key], args);

    /// <summary>
    /// Text for the places that must work even when localization itself is what failed (the start-up and unhandled-error dialogs): the translated
    /// string when the catalog loads, the English <paramref name="english"/> otherwise. Never throws.
    /// </summary>
    public static string Safe(string key, string english, params object[] args)
    {
        try
        {
            return Format(key, args);
        }
        catch (Exception)
        {
            try
            {
                return string.Format(CultureInfo.InvariantCulture, english, args);
            }
            catch (FormatException)
            {
                return english;
            }
        }
    }

    /// <summary>
    /// A counted phrase: <c>{key}.one</c>, <c>.few</c>, <c>.many</c> (Russian) or <c>.one</c>, <c>.other</c> (English),
    /// each with <c>{0}</c> for the number.
    /// </summary>
    public static string Plural(string key, int count, params object[] more)
    {
        var form = Instance.Language == "ru" ? RussianForm(count) : count == 1 ? "one" : "other";
        var pattern = Instance._strings.TryGetValue($"{key}.{form}", out var text) ? text
            : Instance._strings.TryGetValue($"{key}.other", out var other) ? other
            : Instance[$"{key}.{(count == 1 ? "one" : "other")}"];
        return string.Format(Instance.Culture, pattern, [count, .. more]);
    }

    private static string RussianForm(int n)
    {
        var mod10 = n % 10;
        var mod100 = n % 100;
        return mod10 == 1 && mod100 != 11 ? "one" : mod10 is >= 2 and <= 4 && mod100 is < 12 or > 14 ? "few" : "many";
    }

    /// <summary>Switches the language; every binding through <see cref="TExtension"/> updates at once.</summary>
    public void Use(string language)
    {
        var code = Languages.Any(l => l.Code == language) ? language : "en";
        Language = code;
        _strings = code == "en" ? _english : Strings(code);
        _catalog = code == "en" ? new CatalogText() : Catalog(code);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
        LanguageChanged?.Invoke();
    }

    /// <summary>Russian when Windows' display language is Russian, otherwise English.</summary>
    public static string DefaultLanguage()
    {
#if DEBUG
        // Debug builds only: pretend Windows' display language is this one, so the start-up path of a Russian PC can be run on an English one.
        var forced = Environment.GetEnvironmentVariable("MESURA_PREVIEW_LANGUAGE");
        if (forced is "en" or "ru")
        {
            return forced;
        }
#endif
        return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("ru", StringComparison.OrdinalIgnoreCase) ? "ru" : "en";
    }

    // ---- Catalog text ------------------------------------------------------------------------------------------------

    public static string Name(WindowsOperation op) => Instance._catalog.Op(op.Id)?.Name ?? op.Name;

    public static string Summary(WindowsOperation op) =>
        Instance._catalog.Op(op.Id)?.Summary ?? (op.Summary.Length > 0 ? op.Summary : op.Description);

    public static string Description(WindowsOperation op) => Instance._catalog.Op(op.Id)?.Description ?? op.Description;

    /// <summary>
    /// The entry's limitations, followed for a graphics operation by how far it is validated (1.0 F0, F0-04): the status is never in the catalog text, it comes from
    /// <see cref="Mesura.Core.GpuControl.GraphicsValidation"/>, so raising one changes every page at once.
    /// </summary>
    /// <summary>The catalog's limitations alone, without the validation line (the Graphics page shows the validation on its own line, 1.0 F7-01).</summary>
    public static string PlainLimitations(WindowsOperation op) => Instance._catalog.Op(op.Id)?.Limitations ?? op.Limitations;

    public static string Limitations(WindowsOperation op)
    {
        var text = PlainLimitations(op);
        return Mesura.Core.GpuControl.GraphicsValidation.For(op.Id) is { } entry
            ? string.Join(" ", new[] { text, Format("Graphics.Validation.Line", Validation(entry)) }.Where(s => s.Length > 0))
            : text;
    }

    /// <summary>One validation entry in the user's language: the status, and what must pass before it is offered (or offered again).</summary>
    public static string Validation(Mesura.Core.GpuControl.GraphicsValidationEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var status = Get($"Graphics.Validation.{entry.Status}");
        return entry.Withdrawn is not null ? Format($"Graphics.Validation.Withdrawn.{entry.OperationId}", status)   // owner decision Q-1: a write withdrawn, its reading and undo kept
            : entry.ReleasedUnvalidated ? Format("Graphics.Validation.ReleasedUnvalidated", status, entry.Procedure) // 1.0 F3 (F3-03)
            : entry.Status != Mesura.Core.GpuControl.ValidationStatus.HardwareValidated ? Format("Graphics.Validation.HeldBack", status, entry.Procedure)
            : entry.RevalidationPending ? Format("Graphics.Validation.Revalidate", entry.Procedure)
            : status;
    }

    public static IReadOnlyList<string> Steps(WindowsOperation op) =>
        Instance._catalog.Op(op.Id)?.Steps is { Count: > 0 } steps && steps.Count == (op.Manual?.Steps.Count ?? 0) ? steps : op.Manual?.Steps ?? [];

    public static string Consequence(WindowsOperation op) => Instance._catalog.Op(op.Id)?.Consequence ?? op.Observation?.Consequence ?? "";

    public static string Restore(WindowsOperation op) => Instance._catalog.Op(op.Id)?.Restore ?? op.Observation?.Restore ?? "";

    public static string Name(WindowsPreset preset) => Instance._catalog.Preset(preset.Id)?.Name ?? preset.Name;

    public static string Summary(WindowsPreset preset) =>
        Instance._catalog.Preset(preset.Id)?.Summary ?? (preset.Summary.Length > 0 ? preset.Summary : preset.Description);

    public static string Description(WindowsPreset preset) => Instance._catalog.Preset(preset.Id)?.Description ?? preset.Description;

    /// <summary>A profile group's name and summary, and an entry's reason (0.6): translated when the table has them, otherwise the profile file's English.</summary>
    public static string Name(ProfileGroup group) => Instance._catalog.Profiles?.Groups?.GetValueOrDefault(group.Id)?.Name ?? group.Name;

    public static string Summary(ProfileGroup group) => Instance._catalog.Profiles?.Groups?.GetValueOrDefault(group.Id)?.Summary ?? group.Summary;

    public static string Why(ProfileEntry entry) => Instance._catalog.Profiles?.Reasons?.GetValueOrDefault(entry.OperationId) ?? entry.Why;

    /// <summary>
    /// Why an entry isn't applied on this PC, in a few words: the same sentences the lists use for a setting that doesn't apply, and for hardware it is for,
    /// the hardware named.
    /// </summary>
    public static string Reason(PlanEntry entry)
    {
        var code = entry.Reason ?? "";
        if (code.StartsWith(PlanReason.HardwarePrefix, StringComparison.Ordinal))
        {
            var field = code[PlanReason.HardwarePrefix.Length..];
            var unread = entry.State == EntryState.CantTell;
            // The dual-CCD X3D policy (0.9, D054) says what it is in its own words, not as "needs hardware this PC doesn't have".
            if (field is "cpu.x3d-dual-ccd" or "cpu.not-x3d-dual-ccd")
            {
                return Get(unread ? "Plan.Reason.x3d-unread" : field == "cpu.x3d-dual-ccd" ? "Plan.Reason.x3d-only" : "Plan.Reason.x3d-excluded");
            }
            if (field.StartsWith("form.", StringComparison.Ordinal))
            {
                return Get(unread ? "Plan.Reason.form-unread" : "Plan.Reason.form");
            }

            return Format(unread ? "Plan.Reason.hardware-unread" : "Plan.Reason.hardware", Get($"Plan.Hw.{field}"));
        }

        if (PlanReason.AdapterReasonKey(code) is { } adapterKey)
        {
            return Get(adapterKey);
        }

        return Get(code switch
        {
            PlanReason.Build => "Reason.Build",
            PlanReason.Battery => "Reason.Battery",
            PlanReason.ModernStandby => "Reason.ModernStandby",
            PlanReason.Edition => "Reason.Edition",
            PlanReason.Memory => "Reason.Memory",
            PlanReason.Hybrid => "Reason.Hybrid",
            PlanReason.EffectUnsupported => "Reason.Unsupported",
            PlanReason.Absent => "Reason.Absent",
            PlanReason.Blocked => "Reason.Blocked",
            PlanReason.OtherAccount => "Reason.OtherAccount",
            _ => $"Plan.Reason.{code}",
        });
    }

    /// <summary>A catalog category or app category, translated when the table has it.</summary>
    public static string Category(string category) =>
        Instance._catalog.Categories?.TryGetValue(category, out var text) == true ? text : category;

    public static string Impact(OperationImpact impact) => Get($"Impact.{impact}");

    /// <summary>An app setting Mesura carries (Configurations), translated when the table has it.</summary>
    public static string Setting(ConfigSetting setting) =>
        Instance._catalog.ConfigSettings?.TryGetValue(setting.Id, out var text) == true ? text : setting.DisplayName;

    /// <summary>A category of data an app's transfer never carries, translated when the table has it.</summary>
    public static string Exclusion(ConfigExclusion exclusion) =>
        Instance._catalog.ConfigExclusions?.TryGetValue(exclusion.Name, out var text) == true ? text : exclusion.Name;

    // ---- Loading -----------------------------------------------------------------------------------------------------

    private static Stream? Resource(string name) =>
        typeof(Loc).Assembly.GetManifestResourceStream($"Mesura.App.Localization.{name}");

    // A damaged or unreadable language file must not stop the program: that language falls back to English (or to the key), and the start-up log says which file and why.
    private static Dictionary<string, string> Strings(string language) => Read($"{language}.json", () => new Dictionary<string, string>());

    private static CatalogText Catalog(string language) => Read($"catalog-{language}.json", () => new CatalogText());

    private static T Read<T>(string name, Func<T> empty) where T : class
    {
        try
        {
            using var stream = Resource(name);
            return stream is null ? empty() : JsonSerializer.Deserialize<T>(stream, Options) ?? empty();
        }
        catch (Exception e) when (e is JsonException or IOException or InvalidOperationException)
        {
            StartupLog.Note($"localization: {name} could not be read ({e.GetType().Name}: {e.Message}); using the fallback");
            return empty();
        }
    }

    // A property, not a static field: the instance above is built while this class initialises, and a static field declared below it would still be null then
    // (0.4.0-rc1 failed to start on a PC whose Windows language is Russian: the comments in the language files were read with default options).
    private static JsonSerializerOptions? _options;

    private static JsonSerializerOptions Options => _options ??= new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>One language's catalog texts; any field may be missing.</summary>
    public sealed class CatalogText
    {
        public Dictionary<string, OpText>? Operations { get; set; }

        public Dictionary<string, PresetText>? Presets { get; set; }

        public ProfileTexts? Profiles { get; set; }

        public Dictionary<string, string>? Categories { get; set; }


        public Dictionary<string, string>? ConfigSettings { get; set; }

        public Dictionary<string, string>? ConfigExclusions { get; set; }

        public OpText? Op(string id) => Operations?.TryGetValue(id, out var text) == true ? text : null;

        public PresetText? Preset(string id) => Presets?.TryGetValue(id, out var text) == true ? text : null;
    }

    public sealed class OpText
    {
        public string? Name { get; set; }

        public string? Summary { get; set; }

        public string? Description { get; set; }

        public string? Limitations { get; set; }

        public List<string>? Steps { get; set; }

        public string? Consequence { get; set; }

        public string? Restore { get; set; }
    }

    /// <summary>The texts of the profile definitions: group names and summaries by group id, and each operation's reason by operation id.</summary>
    public sealed class ProfileTexts
    {
        public Dictionary<string, GroupText>? Groups { get; set; }

        public Dictionary<string, string>? Reasons { get; set; }
    }

    public sealed class GroupText
    {
        public string? Name { get; set; }

        public string? Summary { get; set; }
    }

    public sealed class PresetText
    {
        public string? Name { get; set; }

        public string? Summary { get; set; }

        public string? Description { get; set; }
    }
}

/// <summary>
/// <c>{l:T Key}</c> in XAML: the interface string for a key, which follows the language when it changes.
/// </summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension(string key) : MarkupExtension
{
    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding($"[{Key}]") { Source = Loc.Instance, Mode = BindingMode.OneWay }.ProvideValue(serviceProvider);
}
