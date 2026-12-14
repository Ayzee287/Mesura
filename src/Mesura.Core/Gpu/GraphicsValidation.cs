namespace Mesura.Core.GpuControl;

/// <summary>How far a graphics writer is validated (research 09-K.1, OD-5): a status of its own, apart from what is known about its benefit.</summary>
public enum ValidationStatus
{
    /// <summary>Written and read back by the owner on real hardware of its maker, with its hardware procedure passed.</summary>
    HardwareValidated,

    /// <summary>Its write, undo and recovery pass against a model of the driver or of Windows (offline tests); never run on real hardware.</summary>
    ModelVerified,

    /// <summary>Only read and shown; Mesura never writes it.</summary>
    ReadOnly,

    /// <summary>Not validated in any way.</summary>
    NotValidated,
}

/// <summary>One graphics operation's validation: its status, the hardware procedure (09) that would raise it, and the maker it is validated for (OD-5: each on its own).</summary>
/// <param name="RevalidationPending">
/// 1.0 P7: the writer was validated on hardware, and code it runs through changed since (OD-5 × existing functions, README N.1a): the earlier validation no longer covers this version, and the
/// procedure must pass again before this version may be called validated. Shown as such; never hidden.
/// </param>
/// <param name="ReleasedUnvalidated">
/// 1.0 F3 (F3-03): a command-line write released before 1.0 without a hardware validation (README N.1a: it keeps its 0.9.0 behaviour and is not held back), whose code 1.0 changed since (P4's
/// gaming-GPU and identity check). Its procedure must pass before this version may be called validated. Never a claim of an earlier validation.
/// </param>
/// <param name="Withdrawn">
/// 1.0 (owner decision Q-1, 2026-12-05): the write this entry describes was withdrawn from the product by an owner decision, not held back for a hardware check: no version of 1.0 writes it,
/// whatever switch is on. The entry and its status stay as they were (they describe what was checked), so changes a development build recorded still read and undo; the text says why.
/// </param>
public sealed record GraphicsValidationEntry(string OperationId, string Maker, ValidationStatus Status, string Procedure, string Note, bool RevalidationPending = false, bool ReleasedUnvalidated = false,
    string? Withdrawn = null)
{
    /// <summary>Whether this version of the writer is covered by a hardware validation (validated, and nothing it runs through changed since).</summary>
    public bool ValidatedInThisVersion => Status == ValidationStatus.HardwareValidated && !RevalidationPending;
}

/// <summary>
/// The validation status of every Graphics operation of Reference and Maximum (1.0 P6; final audit 12 §4.3: "keep the status next to the operation and check by test that no preset holds an operation
/// below hardware-validated"). The rule the tests hold: an operation below <see cref="ValidationStatus.HardwareValidated"/> is held back from the product (<c>WindowsCatalog</c>), so neither a level nor
/// the settings list offers it, and a held-back graphics operation is listed here. Changing a status is the owner's call after the procedure has passed on real hardware (OD-5); no test or model
/// result raises one.
/// </summary>
public static class GraphicsValidation
{
    public static IReadOnlyList<GraphicsValidationEntry> Entries { get; } =
    [
        // Released before 1.0: written and read back on a real RX 9070 XT on 2026-11-04 in the 0.6 order. P2's journal-first order needs HW-A1 again (OD-5 × existing functions). F5-02 (owner decision
        // D1, 2026-12-05): held back until then, in Maximum, the settings list and the command line alike (WindowsCatalog, CommandLineSwitch, AmdGpuChanger); its status is unchanged.
        new("gpu.amd-anti-lag-on", "AMD", ValidationStatus.HardwareValidated, "HW-A1, HW-R1, HW-R2",
            "Written and read back by the command line in the 0.6 write order on a real RX 9070 XT; applying it through a level on a Radeon was never run (research 09-K.1). 1.0 changed its write "
            + "order (journal-first, P2) and its GPU targeting (P1), so HW-A1, including the application through Maximum, and HW-R1/R2 for hybrids must pass.",
            RevalidationPending: true),
        new("display.windowed-optimizations-on", "Windows", ValidationStatus.ModelVerified, "HW-W1", "Token format and write checked offline only. HW-W1-2 (2026-12-02, Windows 11 25H2 26200.9457) turned the Settings switch off and on by hand: no entry reads On, off stores "
            + "=0, on stores =1. Mesura's own write has not run on a real Windows installation yet."),
        new("display.windows-vrr-on", "Windows", ValidationStatus.ModelVerified, "HW-W1", "Token format and write checked offline only."),
        new("gpu.nvidia-power-max", "NVIDIA", ValidationStatus.ModelVerified, "HW-N1, HW-N3, HW-N5", "Base Profile write and undo checked against a model of NVAPI only."),
        new("gpu.nvidia-low-latency-on", "NVIDIA", ValidationStatus.ModelVerified, "HW-N1, HW-N3, HW-N5", "Base Profile write and undo checked against a model of NVAPI only."),
        new("gpu.nvidia-shader-cache-unlimited", "NVIDIA", ValidationStatus.ModelVerified, "HW-N1, HW-N3", "Base Profile write and undo checked against a model of NVAPI only; the header names no unit for other values."),
        new("gpu.nvidia-vrr-set", "NVIDIA", ValidationStatus.ModelVerified, "HW-N1, HW-N4", "Needs a real G-SYNC or G-SYNC Compatible display (OD-5)."),
        new("gpu.amd-frtc-vrr-cap", "AMD", ValidationStatus.ModelVerified, "HW-A4", "Needs a real FreeSync display; whether the frame rate target turns Anti-Lag off on a given driver is unknown (R14)."),
        new("gpu.amd-sam-on", "AMD", ValidationStatus.ModelVerified, "HW-A3", "Whether the driver needs a restart is unknown; a restart request is reported as such, never as applied."),
        new("gpu.amd-freesync-on", "AMD", ValidationStatus.ModelVerified, "HW-A5", "Needs a real FreeSync display."),
    ];

    /// <summary>
    /// 1.0 F2 (F2-03): per-game NVIDIA settings in an existing driver profile (OD-2 = C). Not a catalog operation and in no level: a command-line write, held back with the NVIDIA switch like the Base
    /// Profile writer, and worded from here like every other status. Raised only by the owner after HW-N6 (OD-5).
    /// </summary>
    /// <remarks>
    /// Owner decision Q-1 (2026-12-05, with OD-6): power mode and Low Latency are Base Profile settings only, and per game Mesura only reads. The per-game write is withdrawn
    /// (<see cref="GraphicsValidationEntry.Withdrawn"/>): <c>NvidiaDrsWriter</c> has no per-game write and <c>gpu nvidia game-set</c> refuses. Reading a game's profile, and undoing a per-game change
    /// a development build recorded, stay. The status is left as it was checked.
    /// </remarks>
    public static GraphicsValidationEntry NvidiaPerGame { get; } = new("gpu.nvidia-per-game", "NVIDIA", ValidationStatus.ModelVerified, "HW-N6",
        "Lookup of the profile the driver applies, write and exact undo in an existing game profile checked against a model of NVAPI only; whether a value inherited from the Base Profile reads as "
        + "inherited in a game's profile (A1/A2) is unproven on a real card. The write was withdrawn by owner decision Q-1; reading and the undo of recorded changes remain.",
        Withdrawn: "per game is read only (owner decision Q-1): power mode and Low Latency are set in the Base Profile only (OD-6)");

    /// <summary>
    /// 1.0 F3 (F3-03, README N.1a, P7 §7): the command-line writes of AMD SmartAccess Memory and FreeSync, released in 0.6. Neither was validated on real hardware (on the one
    /// Radeon tried in 0.6 the driver refused SmartAccess Memory; FreeSync was never written on a real card), and P4 changed the code they run through (the write is made only to the GPU games run on,
    /// recognised by its PCI identity), so HW-A3 and HW-A5 must pass before either is called validated. Not catalog operations: the catalog's own entries for them stay held back.
    /// F5-02 (owner decision D1, 2026-12-05): both are held back with <see cref="Support.Experimental.GraphicsAmd"/> until their procedure passes (<see cref="CommandLineSwitch"/>).
    /// </summary>
    public static IReadOnlyList<GraphicsValidationEntry> CommandLineEntries { get; } =
    [
        new("cli.amd-sam", "AMD", ValidationStatus.ModelVerified, "HW-A3",
            "Command-line write since 0.6; on the one Radeon tried the driver refused it (not supported), so a successful write was never seen on real hardware. 1.0 P4 added the gaming-GPU and identity check; "
            + "whether the driver needs a restart is unknown.",
            ReleasedUnvalidated: true),
        new("cli.amd-freesync", "AMD", ValidationStatus.ModelVerified, "HW-A5",
            "Command-line write since 0.6, never written on a real FreeSync display. 1.0 P4 added the gaming-GPU, identity and display-ownership check.",
            ReleasedUnvalidated: true),
    ];

    public static GraphicsValidationEntry? For(string operationId) =>
        operationId.Equals(NvidiaPerGame.OperationId, StringComparison.OrdinalIgnoreCase) ? NvidiaPerGame
        : Entries.FirstOrDefault(e => e.OperationId.Equals(operationId, StringComparison.OrdinalIgnoreCase))
            ?? CommandLineEntries.FirstOrDefault(e => e.OperationId.Equals(operationId, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 1.0 F3 (F3-03): the entry that words a command-line write of one GPU setting: the released command-line path's own entry for AMD SmartAccess Memory and FreeSync (which the command line writes
    /// without a switch), otherwise the catalog operation's (<see cref="ForSetting"/>), whose hold-back the command line shares.
    /// </summary>
    public static GraphicsValidationEntry? ForCommandLine(string vendor, string feature) =>
        vendor.Equals("amd", StringComparison.OrdinalIgnoreCase) && feature.Equals("sam", StringComparison.OrdinalIgnoreCase) ? CommandLineEntries[0]
        : vendor.Equals("amd", StringComparison.OrdinalIgnoreCase) && feature.Equals("freesync", StringComparison.OrdinalIgnoreCase) ? CommandLineEntries[1]
        : ForSetting(vendor, feature);

    /// <summary>
    /// 1.0 P7: the experimental switch a command-line write of this GPU setting needs, or <c>null</c> when the write is released. The command line is a second way into the same writers
    /// as the catalog, so OD-5's hold-back covers it too: NVIDIA's Base Profile writer (P3) and AMD's frame rate target (P4) are not validated on hardware. F5-02 (owner decision D1, 2026-12-05):
    /// no AMD writer is validated in this version (Anti-Lag's 0.6 validation no longer covers the 1.0 write order, HW-A1; SAM and FreeSync were never validated, HW-A3, HW-A5), so every AMD write is
    /// held back with <see cref="Support.Experimental.GraphicsAmd"/>, the command line's Anti-Lag, SAM and FreeSync included. The AMD writer itself checks the same rule before ADLX is loaded.
    /// Reading, previewing and undoing are never held back.
    /// </summary>
    public static string? CommandLineSwitch(string vendor, string feature) =>
        vendor.Equals("nvidia", StringComparison.OrdinalIgnoreCase) ? Support.Experimental.GraphicsNvidia
        : vendor.Equals("amd", StringComparison.OrdinalIgnoreCase) && AmdCommandLineWrites.Contains(feature, StringComparer.OrdinalIgnoreCase) ? Support.Experimental.GraphicsAmd
        : null;

    /// <summary>The AMD settings the command line writes (<c>gpu amd set</c>); every one is held back with the AMD switch since F5-02 (D1).</summary>
    private static readonly string[] AmdCommandLineWrites = [Windows.GpuSetting.AntiLag, Windows.GpuSetting.SmartAccessMemory, Windows.GpuSetting.FreeSync, Windows.GpuSetting.FrameRateTarget];

    /// <summary>Whether a command-line write of this setting is held back now (its switch is off).</summary>
    public static bool CommandLineWriteHeldBack(string vendor, string feature) =>
        CommandLineSwitch(vendor, feature) is { } name && !Support.Experimental.Enabled(name);

    /// <summary>
    /// F5-02 (owner decision D1): whether a write of this AMD switch is held back now, for the AMD writer's own check at its boundary (<c>AmdGpuChanger.Apply</c>, before ADLX is loaded), so no
    /// route around the command line or the catalog (the engine in the command line, a caller of the writer) can write it while the AMD switch is off.
    /// </summary>
    public static bool AmdWriteHeldBack(GpuFeature feature) => CommandLineWriteHeldBack(Windows.GpuSetting.Amd, feature switch
    {
        GpuFeature.AntiLag => Windows.GpuSetting.AntiLag,
        GpuFeature.SmartAccessMemory => Windows.GpuSetting.SmartAccessMemory,
        GpuFeature.FreeSync => Windows.GpuSetting.FreeSync,
        GpuFeature.FrameRateTarget => Windows.GpuSetting.FrameRateTarget,
        _ => feature.ToString().ToLowerInvariant(),
    });

    /// <summary>
    /// Whether the product may offer the operation (only a hardware-validated writer ships, OD-5). F5-02 (D1): validated <b>in this version</b>: a writer validated in an earlier version whose
    /// write changed since (<see cref="GraphicsValidationEntry.RevalidationPending"/>) is not releasable until its procedure passes again; a withdrawn write never is.
    /// </summary>
    public static bool Releasable(string operationId) => For(operationId) is not { } entry || (entry.ValidatedInThisVersion && entry.Withdrawn is null);

    /// <summary>
    /// 1.0 F0 (F0-04): how far an entry is validated, as one English sentence for the command line and logs; the window words the same three cases from the same entry in the user's language. This,
    /// with the entry, is the only place a validation status is put into words: catalog texts carry none, so raising a status here changes every surface at once.
    /// </summary>
    public static string Sentence(GraphicsValidationEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var status = entry.Status switch
        {
            ValidationStatus.HardwareValidated => "validated on real hardware",
            ValidationStatus.ModelVerified => "checked against a model only",
            ValidationStatus.ReadOnly => "shown only",
            _ => "not validated",
        };
        var text = entry.Withdrawn is { } withdrawn ? $"{status}; no longer written: {withdrawn}. Reading stays, and a change recorded earlier can still be undone"
            : entry.ReleasedUnvalidated ? $"{status}; released as a command-line write before 1.0 without a hardware validation, and this version changed how it is written, so it is held back until {entry.Procedure} passes"
            : entry.Status != ValidationStatus.HardwareValidated ? $"{status}; held back until {entry.Procedure} passes"
            : entry.RevalidationPending ? $"validated on real hardware in an earlier version; this version changed how it is written, so it is held back until {entry.Procedure} passes again"
            : status;
        return $"Validation ({entry.Maker}): {text}.";
    }

    /// <summary>The sentence for an operation, or <c>null</c> when it isn't a graphics operation with a validation entry.</summary>
    public static string? Sentence(string operationId) => For(operationId) is { } entry ? Sentence(entry) : null;

    /// <summary>
    /// 1.0 F0 (F0-04): the entry of the catalog operation that writes one GPU setting (<c>nvidia power-mode</c>, <c>amd sam</c>), so the command line's own writers word a setting's validation
    /// from the same place as the catalog; <c>null</c> for a setting no graphics operation writes.
    /// </summary>
    public static GraphicsValidationEntry? ForSetting(string vendor, string feature) =>
        Entries.FirstOrDefault(e => Windows.WindowsCatalog.Full.ById(e.OperationId) is { } op
            && op.GpuSettings.Any(g => g.Vendor.Equals(vendor, StringComparison.OrdinalIgnoreCase) && g.Feature.Equals(feature, StringComparison.OrdinalIgnoreCase)));
}
