using System.Security.Cryptography;

namespace Gdimm.Core;

/// <summary>The public half of a key that releases are signed with, and how it signs.</summary>
sealed record ReleaseKey(string Algorithm, string Pem)
{
    /// <summary>RSA with PSS padding, SHA-256, and a salt as long as the hash (32 bytes).</summary>
    public const string RsaPssSha256 = "rsa-pss-sha256";
    const int SmallestRsa = 3072;

    /// <summary>Whether a signature by this key says anything: an algorithm this build knows, and a key that is large enough.</summary>
    public bool Counts
    {
        get
        {
            if (Algorithm != RsaPssSha256) return false;
            try
            {
                using var key = RSA.Create();
                key.ImportFromPem(Pem);
                return key.KeySize >= SmallestRsa;
            }
            catch (Exception e) when (e is CryptographicException or ArgumentException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Whether this key signed exactly these bytes. Never for an algorithm this build doesn't know, for a key that is too
    /// small, or for a signature that is none.
    /// </summary>
    public bool Signed(byte[] data, byte[] signature)
    {
        if (Algorithm != RsaPssSha256) return false;
        try
        {
            using var key = RSA.Create();
            key.ImportFromPem(Pem);
            return key.KeySize >= SmallestRsa && key.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        }
        catch (Exception e) when (e is CryptographicException or ArgumentException)
        {
            return false;
        }
    }
}

/// <summary>
/// Who may make a release that the manager installs over itself: the public halves of the keys that SHA256SUMS.txt.sig is
/// made with. The private half is not in the repository and not on GitHub, so whoever takes those over still can't make an
/// update that is accepted. One valid signature by any key in the list is enough.
///   the key:       openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:3072 -out key.pem
///   its public half, for the list: openssl pkey -in key.pem -pubout
///   a signature:   openssl dgst -sha256 -sigopt rsa_padding_mode:pss -sigopt rsa_pss_saltlen:-1 -sign key.pem -out SHA256SUMS.txt.sig SHA256SUMS.txt
/// To replace a key, or go over to another algorithm (a new name in ReleaseKey): release a version that knows both, signed with
/// the old key, and from the next release on sign with the new one. Whoever skipped that version has to get the next one by hand.
/// </summary>
static class ReleaseKeys
{
    public static readonly IReadOnlyList<ReleaseKey> All =
    [
        // the key of 2026-12-31. Its private half is kept by the people who make the releases, outside the repository
        new(ReleaseKey.RsaPssSha256, """
            -----BEGIN PUBLIC KEY-----
            MIIBojANBgkqhkiG9w0BAQEFAAOCAY8AMIIBigKCAYEAqi6qERbiLzc8Eh1O/92m
            IwNo68N4y8Jqv3k1bCW2XLXVI+VK/mPuqkcMLQlCca0rGepftBAAXWppeUw1jB2B
            o4CEW4NHsdr+IfnrFOx3/uC6EjRby404jkVkLZh2kxRT4IC77z8JHtH1gdhzmi6j
            rab8TqZ7Rx4qeyUpowh/KYMy8XdqxntqHwaqndogDkyaolHKdpefun1fmUQMOGMJ
            lyZVyYAKcARicvk6rQBSggHbzR0RYXLwiUouBFHJZn2sokWT75bMIkXieWU0lSY2
            Vtkx759iS7NOpcuQojvEv3zj8qwWmyWFzXoU2szqY+33OFsuol9Ij/zLTD6SHBr8
            WlV3+H2CVbxpPWbXb0Iiv+v6qMhvszAjlTOKabf7Pl/FrqPYiA5HbaOmlSD54sDH
            6LsU0Y4j2t07eUjJi4q1E6jPI1kFuM1nwQYagJwwJfKhsjt0J8FYK9rZgYQzXJVS
            vQdIwrDgjpwwdv7XJCjx5Zb4iu+mtzIelB6FFi3Qvvz7AgMBAAE=
            -----END PUBLIC KEY-----
            """),
    ];
}
