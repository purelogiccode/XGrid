namespace XGrid.Frontend.Avalonia.Services.Patches;

/// <summary>The key that verifies the optional offline patch catalog.</summary>
internal static class PatchCatalogSigningKey
{
    /// <summary>
    /// The public half of the patch catalog signing key. The private key is
    /// kept offline and is not part of the source tree.
    /// </summary>
    public const string PublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEIxnFrj6NyC4udi9QXQkDJv3hkqjp
        J8zhEUWn7pQ9G76bE0qwu8lCsyXz9756BkOzzoQAQZWX9ZqcyqygGDtBfQ==
        -----END PUBLIC KEY-----
        """;
}
