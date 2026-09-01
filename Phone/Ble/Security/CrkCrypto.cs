using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Phone.Ble.Security;

/// <summary>
/// Goal.md のセキュリティ方針で使う暗号プリミティブ。
/// PC 側 (CustomRemoteKey/Ble/Security/CrkCrypto.cs) と必ず揃えること。
///
/// 独自の暗号方式は作らない。すべて BCL 標準の範囲。
/// </summary>
internal static class CrkCrypto
{
    public const int KeySize = 32;
    public const int NonceSize = 16;
    public const int TagSize = 16;

    // HKDF の info。用途ごとに変えて鍵を分離する。
    static readonly byte[] InfoPair = "CRK-pair-v1"u8.ToArray();
    static readonly byte[] InfoConfirm = "CRK-confirm-v1"u8.ToArray();
    static readonly byte[] InfoSession = "CRK-session-v1"u8.ToArray();

    public static ECDiffieHellman CreateEphemeralKey() =>
        ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>P-256 の公開鍵を X||Y の生の64バイトで取り出す。QR に載せるため短くする。</summary>
    public static byte[] ExportPublicKey(ECDiffieHellman ecdh)
    {
        var q = ecdh.PublicKey.ExportParameters().Q;
        var bytes = new byte[64];
        q.X.CopyTo(bytes, 0);
        q.Y.CopyTo(bytes, 32);
        return bytes;
    }

    public static ECDiffieHellmanPublicKey ImportPublicKey(ReadOnlySpan<byte> raw)
    {
        if (raw.Length != 64) throw new ArgumentException("公開鍵は64バイトである必要があります。", nameof(raw));

        var parameters = new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = raw[..32].ToArray(), Y = raw[32..].ToArray() },
        };
        parameters.Validate();
        using var peer = ECDiffieHellman.Create(parameters);
        return peer.PublicKey;
    }

    /// <summary>
    /// 長期鍵 PairingKey を導出する。salt に双方の公開鍵を入れて、
    /// 同じ共有秘密でも組み合わせが違えば別の鍵になるようにする。
    /// </summary>
    public static byte[] DerivePairingKey(
        ECDiffieHellman self, ECDiffieHellmanPublicKey peer, byte[] pcPublicKey, byte[] phonePublicKey)
    {
        byte[] salt = Concat(pcPublicKey, phonePublicKey);

        // ECDH の生の共有秘密を取り出し、HKDF は明示的に掛ける。
        // DeriveKeyFromHash 系は HKDF ではないので使わない。
        byte[] shared = self.DeriveRawSecretAgreement(peer);
        try
        {
            return HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, KeySize, salt, InfoPair);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(shared);
        }
    }

    /// <summary>
    /// 目視確認用の6桁コード。QR を使わない経路では、これが中間者攻撃への
    /// 唯一の防御になる。
    /// </summary>
    public static string DeriveConfirmCode(byte[] pairingKey)
    {
        byte[] material = HKDF.DeriveKey(HashAlgorithmName.SHA256, pairingKey, 4, salt: null, InfoConfirm);
        uint value = BinaryPrimitives.ReadUInt32BigEndian(material);
        return (value % 1000000).ToString("D6");
    }

    /// <summary>
    /// 接続ごとのセッション鍵。長期鍵そのものは線に流さない。
    /// </summary>
    public static byte[] DeriveSessionKey(byte[] pairingKey, byte[] nonceClient, byte[] nonceServer) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, pairingKey, KeySize,
            salt: Concat(nonceClient, nonceServer), info: InfoSession);

    public static byte[] ComputeConfirmMac(byte[] sessionKey, string label, byte[] nonceClient, byte[] nonceServer)
    {
        byte[] data = Concat(Encoding.ASCII.GetBytes(label), nonceClient, nonceServer);
        return HMACSHA256.HashData(sessionKey, data);
    }

    public static byte[] RandomBytes(int length) => RandomNumberGenerator.GetBytes(length);

    public static bool FixedTimeEquals(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b) =>
        CryptographicOperations.FixedTimeEquals(a, b);

    public static byte[] Concat(params byte[][] parts)
    {
        var result = new byte[parts.Sum(p => p.Length)];
        int offset = 0;
        foreach (var part in parts)
        {
            part.CopyTo(result, offset);
            offset += part.Length;
        }
        return result;
    }

    /// <summary>
    /// 実行環境で必要なプリミティブが揃っているか確かめる。
    /// Goal.md の未決事項「AesGcm が MAUI の Android/iOS で使えるか」への回答。
    /// </summary>
    public static string SelfTest()
    {
        var report = new StringBuilder();
        report.Append($"AesGcm.IsSupported={AesGcm.IsSupported} ");

        try
        {
            using var a = CreateEphemeralKey();
            using var b = CreateEphemeralKey();
            byte[] aPub = ExportPublicKey(a);
            byte[] bPub = ExportPublicKey(b);

            byte[] k1 = DerivePairingKey(a, ImportPublicKey(bPub), aPub, bPub);
            byte[] k2 = DerivePairingKey(b, ImportPublicKey(aPub), aPub, bPub);
            report.Append($"ECDH+HKDF={(FixedTimeEquals(k1, k2) ? "OK" : "NG")} ");
            report.Append($"confirm={DeriveConfirmCode(k1)} ");

            byte[] session = DeriveSessionKey(k1, RandomBytes(NonceSize), RandomBytes(NonceSize));
            report.Append($"session={session.Length}B ");

            byte[] plain = "hello"u8.ToArray();
            byte[] nonce = RandomBytes(12);
            byte[] cipher = new byte[plain.Length];
            byte[] tag = new byte[TagSize];
            using (var gcm = new AesGcm(session, TagSize))
            {
                gcm.Encrypt(nonce, plain, cipher, tag);
                byte[] decrypted = new byte[plain.Length];
                gcm.Decrypt(nonce, cipher, tag, decrypted);
                report.Append($"AES-GCM={(decrypted.SequenceEqual(plain) ? "OK" : "NG")}");
            }
        }
        catch (Exception ex)
        {
            report.Append($"例外: {ex.GetType().Name}: {ex.Message}");
        }

        return report.ToString();
    }
}
