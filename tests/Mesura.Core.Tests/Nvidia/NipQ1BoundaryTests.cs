using Mesura.Core.Nvidia;

namespace Mesura.Core.Tests.Nvidia;

/// <summary>
/// The boundary between the 0.x NVIDIA profile import (D031/D032/D036, kept unchanged by OD-1) and Q-1 (2026-12-05: no NVIDIA per-game write in 1.0), documented
/// 2026-12-12 in docs/graphics-1.0.md §8.1. Every file Mesura itself can import is a Base Profile file with no program in it, so the import sets values for every
/// application and never creates, changes or fills an application profile (OD-2). The file contents are not changed here; this only pins what they already are.
/// </summary>
public sealed class NipQ1BoundaryTests
{
    [Fact]
    public void Every_built_in_profile_is_one_base_profile_with_no_program_so_the_import_is_never_a_per_game_write()
    {
        Assert.Equal(3, NvidiaProfiles.All.Count);
        Assert.All(NvidiaProfiles.All, profile =>
        {
            var parsed = NipFile.Parse(NipFile.Decode(profile.Bytes()));
            var only = Assert.Single(parsed);
            Assert.True(only.IsGlobal, $"{profile.Id} holds a profile other than the Base Profile");
            Assert.Empty(only.Executables);
            Assert.NotEmpty(only.Settings);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public void The_copy_fitted_to_the_pc_is_still_one_base_profile_with_no_program(bool? hasBattery)
    {
        Assert.All(NvidiaProfiles.All, profile =>
        {
            var portable = NvidiaProfilePortability.Adapt(profile.Bytes(), hasBattery);
            var only = Assert.Single(portable.Profiles);
            Assert.True(only.IsGlobal);
            Assert.Empty(only.Executables);
            var reparsed = Assert.Single(NipFile.Parse(NipFile.Decode(portable.Content)));
            Assert.True(reparsed.IsGlobal);
            Assert.Empty(reparsed.Executables);
        });
    }

    [Fact]
    public void A_profile_id_mesura_does_not_carry_is_refused_so_no_other_file_can_be_named_for_import()
    {
        var (bytes, error) = NvidiaProfiles.Load(new NvidiaProfileRef("someone-elses-profile", new string('0', 64)));
        Assert.Null(bytes);
        Assert.Contains("isn't one this build carries", error, StringComparison.Ordinal);
    }
}
