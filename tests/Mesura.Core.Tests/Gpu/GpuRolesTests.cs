using System.Text.Json;
using System.Text.Json.Serialization;
using Mesura.Core.GpuControl;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.GpuRoleRule;

/// <summary>
/// The GPU role rule (1.0 P1, research 05-F.2): which adapter games run on, from Windows' own high-performance order, never from the enumeration order or a name, and "unknown" whenever the signals
/// are missing or disagree. Every PC here is a model: the rule is not yet proven on a real hybrid (HW-R1/HW-R2 are the owner's hardware procedures).
/// </summary>
public sealed class GpuRolesTests
{
    private static GpuAdapterFact Gpu(string luid, string name, int vendor, bool? integrated, bool? hardware = true, int device = 0x1000) =>
        new(luid, name, vendor, device, 0, integrated, hardware, "1.0", integrated == true ? 0UL : 8UL << 30);

    private static readonly GpuAdapterFact BasicRender = Gpu("S", "Microsoft Basic Render Driver", 0x1414, integrated: false, hardware: false, device: 0x8C);

    [Fact]
    public void One_hardware_gpu_is_the_gaming_one_without_any_order_and_a_software_adapter_beside_it_is_never_gaming()
    {
        var iris = Gpu("I", "Intel(R) Iris(R) Xe Graphics", GpuRoles.IntelVendorId, integrated: true);

        // DXCore's HighPerformance order alone ranked the Basic Render Driver first on the development PC: software adapters are not ranked by the rule.
        var roles = GpuRoles.Assess([BasicRender, iris], ["S", "I"], ["I"]);

        Assert.Equal(GpuRoleBasis.SingleHardwareAdapter, roles.Basis);
        Assert.Same(iris, roles.Gaming!.Adapter);
        Assert.Equal(GpuRole.Idle, roles.Adapters.Single(a => a.Adapter == BasicRender).Role);
        Assert.Equal(1, roles.Gaming.DisplaysDriven);
    }

    [Fact]
    public void Intel_igpu_and_nvidia_dgpu_the_gaming_one_is_first_in_windows_high_performance_order_whatever_the_enumeration_order()
    {
        var intel = Gpu("I", "Intel(R) UHD Graphics 770", GpuRoles.IntelVendorId, integrated: true);
        var nvidia = Gpu("N", "NVIDIA GeForce RTX 4070", GpuRoles.NvidiaVendorId, integrated: false);

        // The adapters come in enumeration order iGPU first; Windows' order puts the NVIDIA card first.
        var roles = GpuRoles.Assess([intel, nvidia], ["N", "I", "S"], ["I"]);

        Assert.Equal(GpuRoleBasis.WindowsHighPerformanceOrder, roles.Basis);
        Assert.Same(nvidia, roles.Gaming!.Adapter);
        Assert.Equal(GpuRole.DisplayOnly, roles.Adapters.Single(a => a.Adapter == intel).Role);   // the monitor is on the iGPU: shown, not hidden
        Assert.Equal(0, roles.Gaming.HighPerformanceRank);
        Assert.Contains("NVIDIA GeForce RTX 4070", roles.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void G01_shape_amd_igpu_and_nvidia_dgpu_the_nvidia_card_is_the_gaming_one_and_the_radeon_drives_the_panel()
    {
        var radeon = Gpu("R", "AMD Radeon(TM) Graphics", GpuRoles.AmdVendorId, integrated: true, device: 0x1636);
        var rtx = Gpu("N", "NVIDIA GeForce RTX 3060 Laptop GPU", GpuRoles.NvidiaVendorId, integrated: false, device: 0x2560);

        var roles = GpuRoles.Assess([radeon, rtx], ["N", "R"], ["R"]);

        Assert.Same(rtx, roles.Gaming!.Adapter);
        Assert.Equal(GpuRole.DisplayOnly, roles.Adapters.Single(a => a.Adapter == radeon).Role);
    }

    [Fact]
    public void A_second_gpu_with_no_display_is_idle_and_the_display_count_is_per_output()
    {
        var a = Gpu("A", "NVIDIA GeForce RTX 4090", GpuRoles.NvidiaVendorId, integrated: false);
        var b = Gpu("B", "NVIDIA RTX A2000", GpuRoles.NvidiaVendorId, integrated: false);

        var roles = GpuRoles.Assess([a, b], ["A", "B"], ["A", "A"]);

        Assert.Same(a, roles.Gaming!.Adapter);
        Assert.Equal(2, roles.Gaming.DisplaysDriven);
        Assert.Equal(GpuRole.Idle, roles.Adapters.Single(e => e.Adapter == b).Role);
    }

    [Fact]
    public void Windows_ranking_the_integrated_gpu_first_while_a_discrete_one_is_present_is_a_contradiction_and_nobody_is_gaming()
    {
        var intel = Gpu("I", "Intel(R) UHD Graphics", GpuRoles.IntelVendorId, integrated: true);
        var nvidia = Gpu("N", "NVIDIA GeForce RTX 3050", GpuRoles.NvidiaVendorId, integrated: false);

        var roles = GpuRoles.Assess([intel, nvidia], ["I", "N"], ["I"]);

        Assert.Equal(GpuRoleBasis.OrderContradicts, roles.Basis);
        Assert.Null(roles.Gaming);
        Assert.False(roles.GamingKnown);
        Assert.All(roles.Adapters, e => Assert.Equal(GpuRole.Unknown, e.Role));
    }

    [Fact]
    public void Several_gpus_without_windows_order_or_with_an_order_that_leaves_one_out_are_unknown_never_the_first_listed()
    {
        var intel = Gpu("I", "Intel(R) UHD Graphics", GpuRoles.IntelVendorId, integrated: true);
        var nvidia = Gpu("N", "NVIDIA GeForce RTX 3050", GpuRoles.NvidiaVendorId, integrated: false);

        var noOrder = GpuRoles.Assess([nvidia, intel], null, ["I"]);
        Assert.Equal(GpuRoleBasis.OrderUnreadable, noOrder.Basis);
        Assert.Null(noOrder.Gaming);

        var partial = GpuRoles.Assess([nvidia, intel], ["I"], ["I"]);
        Assert.Equal(GpuRoleBasis.OrderUnreadable, partial.Basis);
        Assert.Null(partial.Gaming);
    }

    [Fact]
    public void A_missing_hardware_or_integrated_flag_on_a_multi_gpu_pc_is_unknown()
    {
        var intel = Gpu("I", "Intel(R) UHD Graphics", GpuRoles.IntelVendorId, integrated: null);
        var nvidia = Gpu("N", "NVIDIA GeForce RTX 3050", GpuRoles.NvidiaVendorId, integrated: false);
        Assert.Equal(GpuRoleBasis.KindUnreadable, GpuRoles.Assess([intel, nvidia], ["N", "I"], []).Basis);

        var unsure = Gpu("X", "Unknown adapter", 0x1234, integrated: false, hardware: null);
        var single = Gpu("N", "NVIDIA GeForce RTX 3050", GpuRoles.NvidiaVendorId, integrated: false);
        var roles = GpuRoles.Assess([unsure, single], ["N", "X"], []);
        Assert.Equal(GpuRoleBasis.KindUnreadable, roles.Basis);
        Assert.Null(roles.Gaming);
    }

    [Fact]
    public void Two_discrete_cards_take_windows_order_and_the_names_play_no_part()
    {
        // The "smaller" card is ranked first by Windows (for example an eGPU the user made the default): the rule follows Windows, not memory size or a name.
        var big = Gpu("B", "NVIDIA GeForce RTX 4090", GpuRoles.NvidiaVendorId, integrated: false);
        var small = Gpu("S", "AMD Radeon RX 6400", GpuRoles.AmdVendorId, integrated: false);

        Assert.Same(small, GpuRoles.Assess([big, small], ["S", "B"], ["B"]).Gaming!.Adapter);
    }

    [Fact]
    public void No_hardware_adapter_or_an_unreadable_list_has_no_gaming_gpu_and_says_why()
    {
        var software = GpuRoles.Assess([BasicRender], null, ["S"]);
        Assert.Equal(GpuRoleBasis.NoHardwareAdapter, software.Basis);
        Assert.Null(software.Gaming);
        Assert.Equal(GpuRole.DisplayOnly, Assert.Single(software.Adapters).Role);

        var unread = GpuRoles.Assess(null, null, null, ["DXCoreCreateAdapterFactory failed"]);
        Assert.Equal(GpuRoleBasis.AdaptersUnreadable, unread.Basis);
        Assert.Empty(unread.Adapters);
        Assert.Equal(["DXCoreCreateAdapterFactory failed"], unread.Problems);
    }

    [Fact]
    public void An_unreadable_display_list_leaves_the_gaming_gpu_known_and_the_other_roles_unknown()
    {
        var intel = Gpu("I", "Intel(R) UHD Graphics", GpuRoles.IntelVendorId, integrated: true);
        var nvidia = Gpu("N", "NVIDIA GeForce RTX 4070", GpuRoles.NvidiaVendorId, integrated: false);

        var roles = GpuRoles.Assess([intel, nvidia], ["N", "I"], null);

        Assert.Same(nvidia, roles.Gaming!.Adapter);
        Assert.Null(roles.Gaming.DisplaysDriven);
        Assert.Equal(GpuRole.Unknown, roles.Adapters.Single(a => a.Adapter == intel).Role);
    }

    [Fact]
    public void Every_basis_has_an_english_sentence()
    {
        Assert.All(Enum.GetValues<GpuRoleBasis>(), basis => Assert.DoesNotContain(basis.ToString(), GpuRoles.Describe(basis, null), StringComparison.Ordinal));
    }

    // ---- what `mesura gpu roles` prints --------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_command_line_text_names_every_adapter_its_role_the_basis_and_the_anti_lag_target()
    {
        var radeon = Gpu("R", "AMD Radeon(TM) Graphics", GpuRoles.AmdVendorId, integrated: true, device: 0x1636);
        var rtx = Gpu("N", "NVIDIA GeForce RTX 3060 Laptop GPU", GpuRoles.NvidiaVendorId, integrated: false, device: 0x2560);
        var roles = GpuRoles.Assess([radeon, rtx], ["N", "R"], ["R"]);
        var antiLag = new GpuFeatureReading(GpuAvailability.Available, "AMD Radeon(TM) Graphics", 0, true, true, null, null, GpuTarget.NotGaming, "Games here run on NVIDIA GeForce RTX 3060 Laptop GPU.");

        var text = GpuRoleText.Render(roles, antiLag);

        Assert.StartsWith("GPU roles (read only; nothing was changed).", text, StringComparison.Ordinal);
        Assert.Contains("Basis: WindowsHighPerformanceOrder.", text, StringComparison.Ordinal);
        Assert.Contains("Adapter 0: AMD Radeon(TM) Graphics  (1002:1636 rev 00)", text, StringComparison.Ordinal);
        Assert.Contains("Role: display only", text, StringComparison.Ordinal);
        Assert.Contains("Role: gaming", text, StringComparison.Ordinal);
        Assert.Contains("Windows high-performance rank: 0", text, StringComparison.Ordinal);
        Assert.Contains("target: not the gaming GPU, so Anti-Lag is not for this PC (Games here run on NVIDIA GeForce RTX 3060 Laptop GPU.)", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_command_line_text_lists_the_amd_driver_gpus_with_their_ids_as_given_so_the_target_can_be_confirmed_on_a_real_pc()
    {
        var roles = GpuRoles.Assess([Gpu("A", "AMD Radeon RX 9070 XT", GpuRoles.AmdVendorId, integrated: false, device: 0x7550)], null, ["A"]);
        var lines = new[]
        {
            new DriverGpuLine(0, "AMD Radeon RX 9070 XT", "VendorId '1002', DeviceId '7550', RevisionId 'C0', PnP 'PCI\\VEN_1002&DEV_7550&SUBSYS_24161002&REV_C0'", "1002:7550 rev C0 (from ids)", null, true),
            new DriverGpuLine(1, "AMD Radeon(TM) Graphics", "VendorId 'none', DeviceId 'none', RevisionId 'none', PnP 'none'", null, "ADLX gave no usable PCI identity.", false),
        };

        var text = GpuRoleText.Render(roles, null, lines);

        Assert.Contains("ADLX GPU 0: AMD Radeon RX 9070 XT; ids as given: VendorId '1002', DeviceId '7550', RevisionId 'C0'", text, StringComparison.Ordinal);
        Assert.Contains("identity: 1002:7550 rev C0 (from ids); matches the gaming adapter", text, StringComparison.Ordinal);
        Assert.Contains("identity: unreadable (ADLX gave no usable PCI identity.); not the gaming adapter", text, StringComparison.Ordinal);
        Assert.Contains("AMD driver (ADLX): no GPU listed", GpuRoleText.Render(roles, null, []), StringComparison.Ordinal);
        Assert.DoesNotContain("AMD driver (ADLX)", GpuRoleText.Render(roles, null), StringComparison.Ordinal);
    }

    [Fact]
    public void The_command_line_text_says_unknown_plainly_and_lists_what_could_not_be_read()
    {
        var text = GpuRoleText.Render(GpuRoles.Assess(null, null, null, ["DXCoreCreateAdapterFactory failed: 0x80004005"]), GpuFeatureReading.None(GpuAvailability.Unreadable, "no ADLX"));

        Assert.Contains("Couldn't tell which graphics adapter games run on", text, StringComparison.Ordinal);
        Assert.Contains("(note) DXCoreCreateAdapterFactory failed: 0x80004005", text, StringComparison.Ordinal);
        Assert.Contains("AMD Anti-Lag: the driver wasn't read (Unreadable: no ADLX).", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_json_the_command_line_prints_carries_the_roles_by_name_and_the_gaming_adapter()
    {
        var nvidia = Gpu("N", "NVIDIA GeForce RTX 4070", GpuRoles.NvidiaVendorId, integrated: false);
        var roles = GpuRoles.Assess([Gpu("I", "Intel(R) UHD Graphics", GpuRoles.IntelVendorId, integrated: true), nvidia], ["N", "I"], ["N"]);

        var json = JsonSerializer.Serialize(new { roles, antiLag = (GpuFeatureReading?)null }, new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } });
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement.GetProperty("roles");

        Assert.Equal("WindowsHighPerformanceOrder", r.GetProperty("Basis").GetString());
        Assert.Equal("NVIDIA GeForce RTX 4070", r.GetProperty("Gaming").GetProperty("Adapter").GetProperty("Name").GetString());
        Assert.Equal(["Idle", "Gaming"], r.GetProperty("Adapters").EnumerateArray().Select(a => a.GetProperty("Role").GetString()));
        Assert.True(r.GetProperty("GamingKnown").GetBoolean());
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("antiLag").ValueKind);
    }
}
