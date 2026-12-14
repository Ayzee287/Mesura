using System.Security.Cryptography;

namespace Mesura.Setup.Windows.Nvidia;

/// <summary>
/// What a profile file handed to NVIDIA Profile Inspector's import must be, byte for byte: its length and SHA-256, taken from a source Mesura trusts (the bytes it rendered itself, or the
/// integrity record of a backup kept where only administrators can write, <see cref="ProtectedNvidiaBackups"/>). The file is compared with it while it is copied into the folder the import
/// runs from (<see cref="ProfileInspectorStager.StageImportFile"/>), so what NVIDIA Profile Inspector reads is what was checked (2026-12-12).
/// </summary>
public sealed record ImportCheck(long Length, string Sha256)
{
    /// <summary>The check for <paramref name="content"/>.</summary>
    public static ImportCheck Of(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return new ImportCheck(content.LongLength, Convert.ToHexString(SHA256.HashData(content)));
    }

    /// <summary>Whether a file of <paramref name="length"/> bytes hashing to <paramref name="sha256"/> is the one this check names.</summary>
    public bool Matches(long length, string sha256) => length == Length && string.Equals(sha256, Sha256, StringComparison.OrdinalIgnoreCase);
}
