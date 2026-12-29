using System.Collections.Generic;

namespace XGrid.Xbe;

/// <summary>
/// The certificate fields an Xbox uses to derive per-title signing keys:
/// the title id, its signature key and the alternate title ids and keys.
/// </summary>
public sealed class XbeTitleKeys
{
    internal XbeTitleKeys(
        uint titleId,
        byte[] signatureKey,
        IReadOnlyList<uint> alternateTitleIds,
        IReadOnlyList<byte[]> alternateSignatureKeys)
    {
        TitleId = titleId;
        SignatureKey = signatureKey;
        AlternateTitleIds = alternateTitleIds;
        AlternateSignatureKeys = alternateSignatureKeys;
    }

    /// <summary>Gets the certificate title id.</summary>
    public uint TitleId { get; }

    /// <summary>Gets the 16-byte title signature key.</summary>
    public byte[] SignatureKey { get; }

    /// <summary>Gets the 16 alternate title ids (zero entries are unused).</summary>
    public IReadOnlyList<uint> AlternateTitleIds { get; }

    /// <summary>
    /// Gets the alternate signature keys in the same order as
    /// <see cref="AlternateTitleIds"/>, or an empty list for a short certificate.
    /// </summary>
    public IReadOnlyList<byte[]> AlternateSignatureKeys { get; }
}
