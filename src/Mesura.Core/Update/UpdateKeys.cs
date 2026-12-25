namespace Mesura.Core.Update;

/// <summary>
/// The public keys the app trusts to sign update manifests (SubjectPublicKeyInfo, base64). The private halves are files kept by the
/// owner outside the repository (docs/updates.md, docs/signing-key.md). To change keys without stranding installed copies, ship a release signed by the
/// old key whose app also lists the new one, then retire the old one a release later. A public key is not a secret.
/// </summary>
public static class UpdateKeys
{
    /// <summary>The keys that sign what is published. The build the installer ships trusts these and nothing else.</summary>
    public static readonly IReadOnlyList<string> Production =
    [
        // 2026-10-29: the first release key.
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEvM6ylYEeJHTyrgGT8VQhpyX6wc4h7vzyOQBEnA3Vf8z/5MGhLg/XCAtjnmX4b1fsZ7MFBECQNOo4tOFyFpoZZg==",
    ];

    /// <summary>
    /// D-105 (2026-12-18): the TEST key for update end-to-end runs (its private half: <c>%USERPROFILE%\.mesura-test-signing\update-signing-test.pk8</c>).
    /// Trusted only by a build made on purpose with <c>-p:MesuraTestUpdateKey=true</c>; <c>mesura-release check</c> and <c>verify</c> refuse a manifest it signed.
    /// </summary>
    public const string Test = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEnF5cxknPXDx9xgmHW6zP5om/XzpeKv7GCoQAqbeAUfM+/9fregkDEV2LOolMDvx2DAmFYOEQ4MUO6M8mbBDFMw==";

    /// <summary>The keys this build accepts an update from.</summary>
    public static readonly IReadOnlyList<string> Trusted =
#if MESURA_TEST_UPDATE_KEY
        [.. Production, Test];
#else
        Production;
#endif

    /// <summary>Whether this is a test-key build (never one to publish).</summary>
    public static bool TestKeyTrusted => Trusted.Contains(Test);
}
