using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace AloneVpn.Service;

/// <summary>Encrypts what must not sit on disk in the clear (VPN passwords).</summary>
internal interface ISecretProtector
{
    byte[] Protect(byte[] secret);

    /// <summary>Null when the data cannot be decrypted, e.g. it was stored by another account.</summary>
    byte[]? Unprotect(byte[] stored);
}

/// <summary>
/// Stores the secret as it is. Used on Linux, which has no counterpart to
/// DPAPI for a system service: the protection there is the service's data
/// directory, readable by root only, the same way NetworkManager keeps VPN
/// secrets. Encrypting with a key stored next to the data would add nothing.
/// </summary>
internal sealed class FilePermissionProtector : ISecretProtector
{
    public byte[] Protect(byte[] secret) => secret;
    public byte[]? Unprotect(byte[] stored) => stored;
}

/// <summary>
/// Windows DPAPI under the account the service runs as. Only that account
/// can decrypt, so a stored password is useless to other users of the
/// machine and on any other machine.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class DpapiProtector : ISecretProtector
{
    private static readonly byte[] Entropy = "AloneVpn.Credentials.v1"u8.ToArray();

    public byte[] Protect(byte[] secret) =>
        ProtectedData.Protect(secret, Entropy, DataProtectionScope.CurrentUser);

    public byte[]? Unprotect(byte[] stored)
    {
        try
        {
            return ProtectedData.Unprotect(stored, Entropy, DataProtectionScope.CurrentUser);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
