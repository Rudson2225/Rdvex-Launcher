using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using RedeNerd.Application.Abstractions;

namespace RedeNerd.Infrastructure.Security;

/// <summary>
/// Ed25519 detached signatures, used for network-published modpack manifests and
/// launcher releases.
///
/// The .NET BCL has no Ed25519, so BouncyCastle provides it. The algorithm choice
/// itself is not load-bearing: <see cref="ISignatureService"/> is the port, and
/// swapping the implementation does not touch callers.
///
/// Key handling, which is the part that matters:
///   * only the 32-byte *public* key ever ships in the launcher;
///   * the private key lives in the publishing service's secret store and is never
///     read by any code path reachable from a player-facing process;
///   * a manifest is rejected before installation if the signature does not verify
///     against a key we already trust.
/// </summary>
public sealed class Ed25519SignatureService : ISignatureService
{
    public const int PublicKeySizeBytes = 32;
    public const int PrivateKeySizeBytes = 32;
    public const int SignatureSizeBytes = 64;
    public const int SeedSize = 32;

    public int PublicKeySize => PublicKeySizeBytes;

    public int PrivateKeySize => PrivateKeySizeBytes;

    public byte[] Sign(ReadOnlySpan<byte> data, ReadOnlySpan<byte> privateKey)
    {
        if (privateKey.Length != SeedSize)
        {
            throw new CryptographicException(
                $"Chave privada Ed25519 deve ter {SeedSize} bytes, recebido {privateKey.Length}.");
        }

        var signer = new Ed25519Signer();
        signer.Init(true, new Ed25519PrivateKeyParameters(privateKey.ToArray(), 0));
        signer.BlockUpdate(data.ToArray(), 0, data.Length);
        return signer.GenerateSignature();
    }

    public bool Verify(ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature, ReadOnlySpan<byte> publicKey)
    {
        if (publicKey.Length != PublicKeySizeBytes || signature.Length != SignatureSizeBytes)
        {
            return false;
        }

        try
        {
            var verifier = new Ed25519Signer();
            verifier.Init(false, new Ed25519PublicKeyParameters(publicKey.ToArray(), 0));
            verifier.BlockUpdate(data.ToArray(), 0, data.Length);
            return verifier.VerifySignature(signature.ToArray());
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Derives the public key that corresponds to a private seed.</summary>
    public static byte[] DerivePublicKey(ReadOnlySpan<byte> seed)
    {
        if (seed.Length != SeedSize)
        {
            throw new CryptographicException(
                $"Semente Ed25519 deve ter {SeedSize} bytes, recebido {seed.Length}.");
        }

        return new Ed25519PrivateKeyParameters(seed.ToArray(), 0).GeneratePublicKey().GetEncoded();
    }

    public static string ToBase64(ReadOnlySpan<byte> value) => Convert.ToBase64String(value);

    public static byte[] FromBase64(string value) => Convert.FromBase64String(value);

    public static byte[] FromUtf8(string value) => Encoding.UTF8.GetBytes(value);
}
