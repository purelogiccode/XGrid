using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace XGrid.Diagnostics.Tests;

/// <summary>Pins the signed-manifest trust boundary used by the updater.</summary>
public sealed class UpdateManifestTests : IDisposable
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    [Fact]
    public void Manifest_VerifiesTheDetachedAndPackageSignatures()
    {
        (byte[] json, string signature) = CreateManifest();

        bool valid = UpdateManifestCodec.TryRead(
            json,
            signature,
            _key.ExportSubjectPublicKeyInfoPem(),
            out UpdateManifest? manifest,
            out string error);

        Assert.True(valid, error);
        Assert.NotNull(manifest);
        Assert.Equal("9.9.9", manifest.Version);
        Assert.Equal(UpdateChannel.Stable, manifest.Channel);
        UpdateManifestAsset asset = Assert.Single(manifest.Assets);
        Assert.Equal("win-x64", asset.Rid);
        Assert.Equal(UpdatePackageKind.Archive, asset.InstallerKind);
    }

    [Fact]
    public void Manifest_VerifiesWithAnyTrustedKeyDuringRotation()
    {
        using ECDsa other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        (byte[] json, string signature) = CreateManifest();

        bool valid = UpdateManifestCodec.TryRead(
            json,
            signature,
            [other.ExportSubjectPublicKeyInfoPem(), _key.ExportSubjectPublicKeyInfoPem()],
            out UpdateManifest? manifest,
            out string error);

        Assert.True(valid, error);
        Assert.Equal("9.9.9", manifest!.Version);
    }

    [Fact]
    public void Manifest_RejectsASignatureFromAnUnknownKey()
    {
        using ECDsa other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        (byte[] json, string signature) = CreateManifest();

        Assert.False(UpdateManifestCodec.TryRead(
            json,
            signature,
            other.ExportSubjectPublicKeyInfoPem(),
            out _,
            out string error));
        Assert.Contains("signature", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Manifest_RejectsTamperedManifestBytes()
    {
        (byte[] json, string signature) = CreateManifest();
        json[10] ^= 0x01;

        Assert.False(UpdateManifestCodec.TryRead(
            json,
            signature,
            _key.ExportSubjectPublicKeyInfoPem(),
            out _,
            out string error));
        Assert.Contains("signature", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Manifest_RejectsATamperedPackageRecord()
    {
        (byte[] json, string signature) = CreateManifest(signPackage: false);

        Assert.False(UpdateManifestCodec.TryRead(
            json,
            signature,
            _key.ExportSubjectPublicKeyInfoPem(),
            out _,
            out string error));
        Assert.Contains("package signature", error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("http://example.test/XGrid-win-x64.zip", "HTTPS")]
    [InlineData("https://example.test/XGrid-win-x64.zip", "size")]
    public void Manifest_RejectsInvalidPackageFields(string url, string expected)
    {
        (byte[] json, string signature) = CreateManifest(
            url: url,
            size: string.Equals(expected, "size", StringComparison.Ordinal) ? 0 : 4);

        Assert.False(UpdateManifestCodec.TryRead(
            json,
            signature,
            _key.ExportSubjectPublicKeyInfoPem(),
            out _,
            out string error));
        Assert.Contains(expected, error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("nightly")]
    [InlineData("BETA")]
    public void Manifest_ReadsOnlyKnownChannels(string channel)
    {
        (byte[] json, string signature) = CreateManifest(channel: channel);

        bool valid = UpdateManifestCodec.TryRead(
            json,
            signature,
            _key.ExportSubjectPublicKeyInfoPem(),
            out UpdateManifest? manifest,
            out string error);

        if (string.Equals(channel, "BETA", StringComparison.Ordinal))
        {
            Assert.True(valid, error);
            Assert.Equal(UpdateChannel.Beta, manifest!.Channel);
        }
        else
        {
            Assert.False(valid);
            Assert.Contains("channel", error, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Manifest_RejectsAnUnsupportedSchema()
    {
        (byte[] json, string signature) = CreateManifest(schema: 2);

        Assert.False(UpdateManifestCodec.TryRead(
            json,
            signature,
            _key.ExportSubjectPublicKeyInfoPem(),
            out _,
            out string error));
        Assert.Contains("schema", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Manifest_RejectsABadSha256()
    {
        (byte[] json, string signature) = CreateManifest(sha256: "not-a-hash");

        Assert.False(UpdateManifestCodec.TryRead(
            json,
            signature,
            _key.ExportSubjectPublicKeyInfoPem(),
            out _,
            out string error));
        Assert.Contains("SHA-256", error, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Disposes the generated key.</summary>
    public void Dispose()
    {
        _key.Dispose();
    }

    private (byte[] Json, string Signature) CreateManifest(
        string version = "9.9.9",
        string channel = "stable",
        int schema = 1,
        string url = "https://example.test/XGrid-win-x64.zip",
        long size = 4,
        string? sha256 = null,
        bool signPackage = true)
    {
        var asset = new UpdateManifestAsset
        {
            Rid = "win-x64",
            Url = url,
            Size = size,
            Sha256 = sha256 ?? Convert.ToHexStringLower(SHA256.HashData("test"u8.ToArray())),
            InstallerKind = UpdatePackageKind.Archive,
        };
        string assetSignature = signPackage
            ? Sign(Encoding.UTF8.GetBytes(UpdateManifestCodec.CreateAssetSignaturePayload(asset)))
            : Convert.ToBase64String(new byte[64]);
        string json = JsonSerializer.Serialize(new
        {
            schema,
            channel,
            version,
            publishedUtc = "2026-12-13T00:00:00Z",
            assets = new[]
            {
                new
                {
                    rid = asset.Rid,
                    url = asset.Url,
                    size = asset.Size,
                    sha256 = asset.Sha256,
                    installerKind = UpdatePackageKinds.ToKey(asset.InstallerKind),
                    signature = assetSignature,
                },
            },
        });
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        return (bytes, Sign(bytes));
    }

    private string Sign(byte[] data)
    {
        return Convert.ToBase64String(_key.SignData(data, HashAlgorithmName.SHA256));
    }
}
