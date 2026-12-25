using System.Text.Json;
using System.Text.Json.Serialization;
using Mesura.Core.Apps;
using Mesura.Core.Config;
using Mesura.Core.Nvidia;
using Mesura.Core.Profiles;
using Mesura.Core.Support;
using Mesura.Core.Windows;

namespace Mesura.Core.Setup;

/// <summary>
/// A setup profile: a hand-editable JSON file that says what to set up on a machine — which apps to install (by id or
/// bundle), which config bundle to import (optionally only for some apps) and which Windows configuration operations
/// and presets to apply. Running it reuses the app installer, the config importer and the Windows configurator as
/// they are; the profile adds only the selection and the order (install, import, then Windows settings).
/// </summary>
/// <param name="ConfigBundle">
/// Path of a config bundle (from <c>config export</c>), relative to the profile file's folder, so a profile and its
/// bundle travel together on a USB stick; or <c>null</c> for none.
/// </param>
/// <param name="ConfigApps">Config port ids to import from the bundle; empty means every app in it.</param>
/// <param name="Nvidia">
/// The NVIDIA driver configuration the profile carries (components, NVCleanstall tweaks, interrupt settings and the NVIDIA
/// profile to import, D032), or <c>null</c>. Running the profile in the app makes it the PC's NVIDIA configuration; the
/// NVIDIA steps themselves run from Setup.
/// </param>
public sealed partial record SetupProfile(
    string Name,
    string Description,
    IReadOnlyList<string> Apps,
    IReadOnlyList<string> Bundles,
    string? ConfigBundle,
    IReadOnlyList<string> ConfigApps,
    IReadOnlyList<string> Windows,
    IReadOnlyList<string> WindowsPresets,
    NvidiaDriverConfig? Nvidia = null)
{
    public const string FileKind = "Mesura.SetupProfile";
    public const int CurrentSchema = 1;

    /// <summary>
    /// Windows operations the file names that this version retired (0.9): kept out of <see cref="Windows"/>, so they are never applied, and listed so the
    /// preview can say so. Undo of what an earlier version applied with them still works from History (<see cref="WindowsCatalog.Retired"/>). Not written
    /// back by <see cref="ToJson"/>.
    /// </summary>
    public IReadOnlyList<string> RetiredWindows { get; init; } = [];

    /// <summary>
    /// 1.0 F5 (F5-03): Windows operations the file names that this build holds back now (<see cref="WindowsCatalog.IsHeldBack"/>: built, not yet validated on real hardware, and their
    /// experimental switch is off), such as a graphics setting saved while the switch was on. Kept out of <see cref="Windows"/>, so they are never applied, and listed so the preview says
    /// so with the reason; never silently dropped. Written back by <see cref="ToJson"/>, so saving the setup again keeps them for a build that offers them.
    /// </summary>
    public IReadOnlyList<string> HeldBackWindows { get; init; } = [];

    /// <summary>The Mesura version that saved the file, for the page to say; <c>null</c> in a file from before 1.1 or written by hand. It decides nothing.</summary>
    public string? SavedWith { get; init; }

    /// <summary>How a description Mesura writes itself starts, the same since the first version: with it, a file it saved is told from one written by hand.</summary>
    public const string SavedOnPrefix = "Saved from a PC by Mesura on ";

    /// <summary>
    /// The single operations of this file that may only have been how the first PC was. A Mesura before 1.1 saved every service, feature, task and plan value that read as wanted, chosen or not, so its
    /// file doesn't say which were chosen. None in a file saved since (they were chosen) or written by hand (they are there on purpose), and none that a level named in the file brings anyway.
    /// </summary>
    public IReadOnlyList<string> UncertainWindows(WindowsCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (SavedWith is not null || !Description.StartsWith(SavedOnPrefix, StringComparison.Ordinal))
        {
            return [];
        }

        var named = WindowsPresets.SelectMany(p => catalog.PresetById(p)?.OperationIds ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. Windows.Where(id => !named.Contains(id) && catalog.ById(id) is { AppxSettings.Count: 0 } operation && MayBeByChance(operation))];
    }

    /// <summary>
    /// The packaged apps Mesura removed on the PC the setup was saved on (<see cref="ChosenHere.RemovedApps"/>), by package name. Only these can be removed on another PC, and only when the user
    /// confirms them there (<see cref="AppRemoval"/>). Kept apart from <see cref="Windows"/>, which an older Mesura applies as it is listed.
    /// </summary>
    public IReadOnlyList<string> RemovedApps { get; init; } = [];

    /// <summary>Every package the profile installs, bundles first then single apps, each once, in that order.</summary>
    public IReadOnlyList<AppPackage> ResolveApps(AppCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return [.. Bundles.SelectMany(b => catalog.Resolve(catalog.BundleById(b)!))
            .Concat(Apps.Select(a => catalog.ById(a)!))
            .DistinctBy(p => p.Id, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The config ports the profile imports, in catalog order.</summary>
    public IReadOnlyList<ConfigPortDefinition> ResolveConfigPorts() =>
        ConfigBundle is null
            ? []
            : [.. ConfigCatalog.All.Where(p => ConfigApps.Count == 0 || ConfigApps.Contains(p.Id, StringComparer.OrdinalIgnoreCase))];

    /// <summary>
    /// What the profile's Windows part applies on this PC (0.9, through <see cref="LevelPlanning.Resolve"/>): a level it names is planned for this PC with the
    /// level's defaults (Maximum when it names both levels); its single operations follow, each obeying the hardware condition a level puts on it. The
    /// operations' order is presets first, then single operations, each once. Retired operations are never in it (<see cref="RetiredWindows"/>). It says what is for this PC; entries that remove
    /// apps are in it too, and <see cref="AppRemoval.Split"/> takes them out before anything is applied.
    /// </summary>
    public WindowsResolution ResolveWindows(PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var removing = RemovedApps.Select(app => context.Catalog.Operations.FirstOrDefault(o => o.AppxSettings.Any(a => a.Name.Equals(app, StringComparison.OrdinalIgnoreCase)))?.Id).OfType<string>();
        return LevelPlanning.Resolve(WindowsPresets, [.. Windows, .. removing], context, ExplicitOperations.LevelConditions);
    }

    /// <summary>
    /// A profile of this machine as it is: the catalog apps that are installed (manual entries and apps that can't be
    /// detected are left out), the Windows operations that are applied (or wait for a restart or a sign-out), and the config bundle saved beside it.
    /// </summary>
    /// <param name="configBundle">The bundle's file name next to the profile, or <c>null</c> when no settings were exported.</param>
    /// <param name="level">
    /// The level the user chose, when it is in place (<see cref="LevelPlanning.SavedLevel"/>): recorded by name, and its settings one by one, because a Mesura up to 1.0.0 doesn't read the name
    /// (<see cref="ToJson"/>). The apps it removes are never listed: what was removed here is <paramref name="removedApps"/>.
    /// </param>
    /// <param name="chosenHere">
    /// The operations chosen on this PC through Mesura (<see cref="ChosenHere.Operations"/>): only those are listed, because how a PC reads is no choice. Without a history (<c>null</c>) the entries
    /// that can't be so by themselves are listed (<see cref="MayBeByChance"/>).
    /// </param>
    /// <param name="removedApps">The apps Mesura removed here (<see cref="ChosenHere.RemovedApps"/>). An entry that removes apps is never listed among the settings.</param>
    public static SetupProfile FromMachine(
        string name, string description, IEnumerable<AppPlanItem> apps, IEnumerable<OperationEvaluation> windows, string? configBundle,
        SavedLevel? level = null, NvidiaDriverConfig? nvidia = null, IReadOnlySet<string>? chosenHere = null,
        IReadOnlyList<string>? removedApps = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(apps);
        ArgumentNullException.ThrowIfNull(windows);
        var states = windows.ToList();
        var ofLevel = (level?.OperationIds ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var listed = (level?.OperationIds ?? []).Where(id => states.Any(w => w.Operation.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && w.Operation.AppxSettings.Count == 0));
        return new SetupProfile(
            name,
            description ?? "",
            [.. apps.Where(a => a.State == InstallState.Installed && a.Package.Source != AppSource.Manual).Select(a => a.Package.Id)],
            [],
            configBundle,
            [],
            [.. listed, .. states.Where(w => InPlace(w, ofLevel) && w.Operation.AppxSettings.Count == 0 && (chosenHere?.Contains(w.Operation.Id) ?? !MayBeByChance(w.Operation)))
                .Select(w => w.Operation.Id)],
            level is null ? [] : [level.Preset.Id],
            nvidia is null ? null : NvidiaDriverConfig.Normalize(nvidia))
        {
            RemovedApps = removedApps ?? [],
        };
    }

    private static bool InPlace(OperationEvaluation w, HashSet<string> covered) =>
        w.Operation.Applicable && w.State is OperationState.Applied or OperationState.PendingRestart && !covered.Contains(w.Operation.Id) && !AtWindowsDefault(w);

    /// <summary>
    /// The settings that are in place here and differ from Windows' defaults, but weren't set with Mesura: not saved, and named so that somebody who set one by hand knows. Services, features, apps
    /// and power values aren't among them: Windows ships many of those that way.
    /// </summary>
    public static IReadOnlyList<WindowsOperation> NotChosen(IEnumerable<OperationEvaluation> windows, SavedLevel? level, IReadOnlySet<string> chosenHere)
    {
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(chosenHere);
        var ofLevel = (level?.OperationIds ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. windows.Where(w => InPlace(w, ofLevel) && !MayBeByChance(w.Operation) && !chosenHere.Contains(w.Operation.Id)).Select(w => w.Operation)];
    }

    /// <summary>
    /// Whether an applied operation is only Windows as it ships rather than a choice: an entry that puts a Windows default
    /// back, or one whose registry values are all absent and count as their default. A saved profile leaves these out,
    /// so it carries what this PC changed (and stays readable by older builds that don't know the newer default entries).
    /// </summary>
    public static bool AtWindowsDefault(OperationEvaluation evaluation)
    {
        ArgumentNullException.ThrowIfNull(evaluation);
        var op = evaluation.Operation;
        if (op.Category == WindowsCatalog.DefaultsCategory)
        {
            return true;
        }

        return op.Registry.Count > 0 && op.Services.Count == 0 && op.Features.Count == 0 && op.Tasks.Count == 0
            && op.PowerPlan is null && op.PowerSettings.Count == 0
            && op.Registry.All(r => r.AbsentMatches && evaluation.Items.Any(i => i.Target == r.Target && i.Current == WindowsEvaluator.NotSet));
    }

    /// <summary>
    /// Whether an operation can read as applied on a PC where nobody chose it: services, features, tasks, plan and network values may be just the way this edition of Windows ships. Carried to
    /// another PC such an entry would change it without anyone having asked for that. A registry value that is there was usually written by somebody, though not always: Windows writes some itself.
    /// </summary>
    public static bool MayBeByChance(WindowsOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return operation.Registry.Count == 0 || operation.Services.Count > 0 || operation.Features.Count > 0 || operation.Tasks.Count > 0 || operation.PowerPlan is not null
            || operation.PowerSettings.Count > 0 || operation.TcpSettings.Count > 0 || operation.SystemSettings.Count > 0 || operation.AppxSettings.Count > 0;
    }

    /// <summary>
    /// The NVIDIA configuration a setup saved on this PC carries: the PC's own (the default one when nothing was changed) with an NVIDIA card, none without one. While the hardware is unread
    /// only a configuration somebody changed is carried, never the default one as if it had been chosen.
    /// </summary>
    public static NvidiaDriverConfig? NvidiaToSave(NvidiaDriverConfig? own, Mesura.Core.Hardware.HardwareProfile? hardware) =>
        hardware is null ? own : hardware.HasNvidia ? NvidiaDriverConfig.Normalize(own) : null;

    /// <summary>Whether this PC takes over the setup's NVIDIA configuration: it has one, and this PC has an NVIDIA card or its hardware couldn't be read.</summary>
    public bool NvidiaApplies(Mesura.Core.Hardware.HardwareProfile? hardware) => Nvidia is not null && hardware?.HasNvidia != false;

    /// <summary>
    /// The profile as a hand-editable file, which <see cref="Parse"/> reads back. A level's name goes into <c>levels</c>, never into <c>windowsPresets</c>: a Mesura up to 1.0.0 applies a level it finds
    /// there as a whole, with every app it removes. It skips <c>levels</c> without a word and takes the settings listed in <c>windows</c>.
    /// </summary>
    public string ToJson() => JsonSerializer.Serialize(
        new ProfileFile(FileKind, CurrentSchema, Name, Description.Length > 0 ? Description : null,
            Apps.Count > 0 ? [.. Apps] : null, Bundles.Count > 0 ? [.. Bundles] : null, ConfigBundle,
            ConfigApps.Count > 0 ? [.. ConfigApps] : null, Windows.Count + HeldBackWindows.Count > 0 ? [.. Windows, .. HeldBackWindows] : null,
            WindowsPresets: null,
            Nvidia is { } nvidia
                ? new NvidiaEntry([.. nvidia.Components], [.. nvidia.Tweaks], nvidia.InterruptPolicy, nvidia.InterruptPriority,
                    nvidia.Profile is { } profile ? new ProfileRefEntry(profile.Id, profile.Sha256) : null)
                : null,
            SavedWith, RemovedApps.Count > 0 ? [.. RemovedApps] : null, WindowsPresets.Count > 0 ? [.. WindowsPresets] : null),
        ProfileJsonContext.Default.ProfileFile);

    /// <summary>
    /// How many settings the setup names beside its level, whose own settings the file lists too. Files up to 1.0.0 also list entries that remove apps there: those are never applied as settings, so
    /// they aren't counted as any.
    /// </summary>
    public int SettingsBesideLevel(WindowsCatalog? catalog)
    {
        var ofLevel = WindowsPresets.SelectMany(p => catalog?.PresetById(p)?.OperationIds ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Windows.Count(id => !ofLevel.Contains(id) && catalog?.ById(id) is not { AppxSettings.Count: > 0 });
    }

    /// <summary>Whether the profile selects anything at all (a profile that doesn't can't be read back).</summary>
    public bool SelectsAnything =>
        Apps.Count > 0 || Bundles.Count > 0 || ConfigBundle is not null || Windows.Count > 0 || WindowsPresets.Count > 0 || RemovedApps.Count > 0 || Nvidia is not null;

    /// <summary>Reads and validates a profile against the app catalog, the config ports and the Windows catalog.</summary>
    /// <exception cref="FormatException">Not a profile, a newer schema, or it names an unknown app, bundle or port.</exception>
    public static SetupProfile Parse(string json, AppCatalog catalog, WindowsCatalog? windowsCatalog = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        ArgumentNullException.ThrowIfNull(catalog);
        windowsCatalog ??= WindowsCatalog.Default;

        ProfileFile? file;
        try
        {
            file = JsonSerializer.Deserialize(json, ProfileJsonContext.Default.ProfileFile);
        }
        catch (JsonException e)
        {
            throw new FormatException($"The profile is not valid JSON: {e.Message}", e);
        }

        if (file is null || !LegacyIdentity.IsKind(file.Kind, FileKind))
        {
            throw new FormatException($"This file is not a setup profile (expected kind '{FileKind}').");
        }

        if (file.SchemaVersion > CurrentSchema)
        {
            throw new FormatException($"The profile uses schema {file.SchemaVersion}; this build reads up to {CurrentSchema}.");
        }

        if (string.IsNullOrWhiteSpace(file.Name))
        {
            throw new FormatException("The profile needs a 'name'.");
        }

        var apps = file.Apps ?? [];
        var bundles = file.Bundles ?? [];
        var configApps = file.ConfigApps ?? [];
        var named = file.Windows ?? [];
        // Files up to 1.0.0, files written by hand and the 1.1.0-preview.1 candidates before this name a level in windowsPresets.
        var windowsPresets = (file.WindowsPresets ?? []).Concat(file.Levels ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (new[] { apps, bundles, configApps, named, windowsPresets }.Any(list => list.Any(string.IsNullOrWhiteSpace)))
        {
            throw new FormatException("The profile has an empty entry in one of its lists.");
        }

        // The apps removed on the other PC: an empty entry says nothing and is dropped; a name this version doesn't know is named in the preview and left alone.
        var removedApps = (file.RemovedApps ?? []).Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // An operation this version retired (0.9) doesn't stop an older file from opening: it is set aside, never applied, and named in the preview. An id
        // that is neither in the catalog nor retired is still an error (a typo, or a file from a newer or edited version).
        var retired = named.Where(w => windowsCatalog.ById(w) is null && WindowsCatalog.Retired.ById(w) is not null)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // 1.0 F5 (F5-03): an operation this build holds back (saved while its experimental switch was on) is set aside the same way, with its own reason; never an error, never applied.
        var heldBack = named.Where(w => windowsCatalog.ById(w) is null && !retired.Contains(w, StringComparer.OrdinalIgnoreCase) && WindowsCatalog.IsHeldBack(w))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var windows = named.Where(w => !retired.Contains(w, StringComparer.OrdinalIgnoreCase) && !heldBack.Contains(w, StringComparer.OrdinalIgnoreCase)).ToList();
        if (windows.FirstOrDefault(w => windowsCatalog.ById(w) is null) is { } badOp)
        {
            throw new FormatException($"The profile names Windows operation '{badOp}', which is not in the Windows catalog.");
        }

        // A guided or manual operation is allowed: a profile saved before the catalog turned an operation into one
        // (taskbar.hide-widgets, 2026-10-22) still loads, and its run shows that operation as guided, changing nothing.
        if (windowsPresets.FirstOrDefault(w => windowsCatalog.PresetById(w) is null) is { } badPreset)
        {
            throw new FormatException($"The profile names Windows preset '{badPreset}', which is not in the Windows catalog.");
        }
        if (apps.FirstOrDefault(a => catalog.ById(a) is null) is { } badApp)
        {
            throw new FormatException($"The profile names app '{badApp}', which is not in the app catalog.");
        }

        if (bundles.FirstOrDefault(b => catalog.BundleById(b) is null) is { } badBundle)
        {
            throw new FormatException($"The profile names bundle '{badBundle}', which is not in the app catalog.");
        }

        if (configApps.FirstOrDefault(c => ConfigCatalog.ById(c) is null) is { } badPort)
        {
            throw new FormatException($"The profile names config app '{badPort}', which has no config support.");
        }

        var bundlePath = string.IsNullOrWhiteSpace(file.ConfigBundle) ? null : file.ConfigBundle;
        if (bundlePath is not null && (Path.IsPathRooted(bundlePath) || bundlePath.Contains(':', StringComparison.Ordinal)))
        {
            throw new FormatException("'configBundle' must be a path relative to the profile's folder, so the profile stays portable.");
        }

        var nvidia = ReadNvidia(file.Nvidia);
        // A file whose only Windows operations are retired still opens, so the preview can say what became of them.
        if (apps.Count == 0 && bundles.Count == 0 && bundlePath is null && named.Count == 0 && windowsPresets.Count == 0 && removedApps.Count == 0 && nvidia is null)
        {
            throw new FormatException("The profile selects nothing: give it 'apps', 'bundles', a 'configBundle', 'levels', 'windows', 'removedApps' or 'nvidia'.");
        }

        return new SetupProfile(file.Name, file.Description ?? "", apps, bundles, bundlePath, configApps, windows, windowsPresets, nvidia) 
        {
            RetiredWindows = retired,
            HeldBackWindows = heldBack,
            RemovedApps = removedApps,
            SavedWith = VersionText().IsMatch(file.SavedWith ?? "") ? file.SavedWith : null,
        };
    }

    /// <summary>
    /// A profile's NVIDIA block, checked: known components and tweaks only, and an NVIDIA profile this build carries with
    /// the same SHA-256 (a profile never switches silently to another file).
    /// </summary>
    private static NvidiaDriverConfig? ReadNvidia(NvidiaEntry? entry)
    {
        if (entry is null)
        {
            return null;
        }

        NvidiaProfileRef? reference = null;
        if (entry.Profile is { } named)
        {
            if (string.IsNullOrWhiteSpace(named.Id) || NvidiaProfiles.ById(named.Id) is not { } builtIn)
            {
                throw new FormatException($"The profile names NVIDIA profile '{named.Id}', which this build doesn't carry.");
            }

            if (!string.Equals(named.Sha256, builtIn.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new FormatException($"The profile's NVIDIA profile '{named.Id}' isn't the file this build carries (its SHA-256 differs).");
            }

            reference = new NvidiaProfileRef(builtIn.Id, builtIn.Sha256);
        }

        var config = new NvidiaDriverConfig(entry.Components ?? [], entry.Tweaks ?? [], entry.InterruptPolicy ?? "", entry.InterruptPriority ?? "", reference);
        if (config.UnknownIds() is { Count: > 0 } unknown)
        {
            throw new FormatException($"The profile's NVIDIA configuration names '{unknown[0]}', which isn't an NVCleanstall component or tweak Mesura knows.");
        }

        return NvidiaDriverConfig.Normalize(config);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^\d{1,4}\.\d{1,4}\.\d{1,4}(-[0-9A-Za-z.-]{1,40})?$")]
    private static partial System.Text.RegularExpressions.Regex VersionText();

    internal sealed record ProfileFile(
        string? Kind, int SchemaVersion, string? Name, string? Description,
        List<string>? Apps, List<string>? Bundles, string? ConfigBundle, List<string>? ConfigApps,
        List<string>? Windows, List<string>? WindowsPresets, NvidiaEntry? Nvidia = null, string? SavedWith = null, List<string>? RemovedApps = null, List<string>? Levels = null);

    internal sealed record NvidiaEntry(List<string>? Components, List<string>? Tweaks, string? InterruptPolicy, string? InterruptPriority, ProfileRefEntry? Profile);

    internal sealed record ProfileRefEntry(string? Id, string? Sha256);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
    WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SetupProfile.ProfileFile))]
internal sealed partial class ProfileJsonContext : JsonSerializerContext;
