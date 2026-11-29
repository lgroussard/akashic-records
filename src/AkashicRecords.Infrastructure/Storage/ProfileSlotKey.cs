using System.Security.Cryptography;
using System.Text;

namespace AkashicRecords.Infrastructure.Storage;

/// <summary>
/// The keys of one profile slot, all derived from its passphrase. Standard primitives only, so that any other
/// implementation (the phone) derives byte-identical keys:
/// <code>
/// master  = PBKDF2-HMAC-SHA256(password = UTF-8(passphrase), salt = UTF-8("akashic.ps.v1"), iterations = 600000, length = 32)
/// dbKey   = HKDF-Expand-SHA256(prk = master, info = UTF-8("db"),   length = 32)   raw SQLCipher key
/// fileKey = HKDF-Expand-SHA256(prk = master, info = UTF-8("file"), length = 32)   AES-256-GCM key of SlotFile
/// idKey   = HKDF-Expand-SHA256(prk = master, info = UTF-8("id"),   length = 32)
/// nameKey = HKDF-Expand-SHA256(prk = master, info = UTF-8("name"), length = 32)   HMAC key of stored file names
/// slotId  = lowercase hex of idKey[0..12]  (24 characters)
/// and, for the copy of the slot kept on the hub (AkashicRecords.Sync.CacheKeys): infos "store", "auth", "rows", "rowid"
/// </code>
/// The passphrase is used as given (no trimming, no normalisation). HKDF-Expand is RFC 5869 step 2 only: master,
/// already uniform, is used directly as the pseudo-random key (no Extract step).
/// </summary>
public sealed class ProfileSlotKey
{
    public const string SaltText = "akashic.ps.v1";
    public const int Iterations = 600_000;
    public const int KeySize = 32;

    private ProfileSlotKey(byte[] master)
    {
        Master = master;
        DbKey = HKDF.Expand(HashAlgorithmName.SHA256, master, KeySize, "db"u8.ToArray());
        FileKey = HKDF.Expand(HashAlgorithmName.SHA256, master, KeySize, "file"u8.ToArray());
        NameKey = HKDF.Expand(HashAlgorithmName.SHA256, master, KeySize, "name"u8.ToArray());
        var idKey = HKDF.Expand(HashAlgorithmName.SHA256, master, KeySize, "id"u8.ToArray());
        SlotId = Convert.ToHexString(idKey, 0, 12).ToLowerInvariant();
    }

    /// <summary>The PBKDF2 output; the only thing handed to a restarted process (the rest is expanded from it).</summary>
    public byte[] Master { get; }

    public byte[] DbKey { get; }
    public byte[] FileKey { get; }
    public byte[] NameKey { get; }
    public string SlotId { get; }

    /// <summary>The keys of the slot's store on the hub (rows and files kept there), expanded from the same master.</summary>
    public AkashicRecords.Sync.CacheKeys CacheKeys => _cacheKeys ??= AkashicRecords.Sync.CacheKeys.FromMaster(Master);
    private AkashicRecords.Sync.CacheKeys? _cacheKeys;

    /// <summary>The SQLCipher raw key, as used in <c>PRAGMA key = "x'…'"</c> (64 lowercase hex digits).</summary>
    public string DbKeyHex => Convert.ToHexString(DbKey).ToLowerInvariant();

    /// <summary>Slow on purpose (600 000 PBKDF2 rounds, about half a second).</summary>
    public static ProfileSlotKey Derive(string passphrase) =>
        new(Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passphrase), Encoding.UTF8.GetBytes(SaltText), Iterations, HashAlgorithmName.SHA256, KeySize));

    public static ProfileSlotKey FromMaster(byte[] master)
    {
        if (master.Length != KeySize) throw new ArgumentException("bad key length", nameof(master));
        return new ProfileSlotKey((byte[])master.Clone());
    }
}
