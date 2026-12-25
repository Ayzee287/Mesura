using System.Security.Cryptography;
using System.Text;
using Mesura.Core.Update;

namespace Mesura.Core.Tests.Update;

/// <summary>
/// D-105 (owner, 2026-12-18): update end-to-end runs sign with a separate TEST key, and the production key signs only what is published. Only a build made on purpose
/// with <c>-p:MesuraTestUpdateKey=true</c> trusts the test key; the build the installer ships trusts the production key alone. Run in Release (the configuration the
/// installer ships) the first test proves it; a test-key build runs it once more and proves it trusts both keys and nothing else.
/// </summary>
public sealed class UpdateKeysTests
{
    [Fact]
    public void An_ordinary_build_trusts_exactly_the_production_key_and_a_test_key_build_adds_only_the_test_key()
    {
#if MESURA_TEST_UPDATE_KEY
        Assert.Equal([.. UpdateKeys.Production, UpdateKeys.Test], UpdateKeys.Trusted);
        Assert.True(UpdateKeys.TestKeyTrusted);
#else
        Assert.Equal(UpdateKeys.Production, UpdateKeys.Trusted);
        Assert.Single(UpdateKeys.Trusted);
        Assert.DoesNotContain(UpdateKeys.Test, UpdateKeys.Trusted);
        Assert.False(UpdateKeys.TestKeyTrusted);
#endif
    }

    [Fact]
    public void The_test_key_is_a_P256_public_key_that_is_not_a_production_key()
    {
        Assert.DoesNotContain(UpdateKeys.Test, UpdateKeys.Production);
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(UpdateKeys.Test), out _);
        Assert.Equal(256, ecdsa.KeySize);
    }

    [Fact]
    public void A_manifest_signed_with_the_test_key_is_refused_for_publication_and_one_signed_with_a_production_key_passes()
    {
        // Stand-in key pairs: neither real private key is ever available to a test.
        var (productionPrivate, productionPublic) = UpdateSignature.NewKeyPair();
        var (testPrivate, testPublic) = UpdateSignature.NewKeyPair();
        var (otherPrivate, _) = UpdateSignature.NewKeyPair();
        string[] production = [Convert.ToBase64String(productionPublic)];
        var test = Convert.ToBase64String(testPublic);
        var manifest = Encoding.UTF8.GetBytes("""{"schema":1,"channel":"preview","version":"1.1.0-preview.1"}""");

        Assert.Empty(ReleaseRules.CheckSignature("update-preview.json", manifest, UpdateSignature.Sign(manifest, productionPrivate), production, test));

        var byTestKey = ReleaseRules.CheckSignature("update-preview.json", manifest, UpdateSignature.Sign(manifest, testPrivate), production, test);
        Assert.Contains(byTestKey, p => p.Contains("TEST key", StringComparison.Ordinal) && p.Contains("update-preview.json", StringComparison.Ordinal));

        Assert.Contains(ReleaseRules.CheckSignature("update-preview.json", manifest, UpdateSignature.Sign(manifest, otherPrivate), production, test),
            p => p.Contains("no production key", StringComparison.Ordinal));

        var edited = Encoding.UTF8.GetBytes("""{"schema":1,"channel":"preview","version":"9.9.9"}""");
        Assert.Contains(ReleaseRules.CheckSignature("update-preview.json", edited, UpdateSignature.Sign(manifest, productionPrivate), production, test),
            p => p.Contains("no production key", StringComparison.Ordinal));
    }

    [Fact]
    public void The_publication_check_uses_the_compiled_production_keys_and_the_compiled_test_key()
    {
        var (otherPrivate, _) = UpdateSignature.NewKeyPair();
        var manifest = Encoding.UTF8.GetBytes("{}");

        // Whatever this build trusts, the publication check names a stranger's signature as not production, never as valid.
        Assert.Contains(ReleaseRules.CheckSignature("update-stable.json", manifest, UpdateSignature.Sign(manifest, otherPrivate)), p => p.Contains("no production key", StringComparison.Ordinal));
    }
}
