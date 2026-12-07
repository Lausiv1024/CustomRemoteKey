using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Kems;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;

namespace Phone.Ble.Security;

/// <summary>
/// Goal.md のセキュリティ方針で使う暗号プリミティブ。
/// PC 側 (CustomRemoteKey/Ble/Security/CrkCrypto.cs) と必ず揃えること。
///
/// 独自の暗号方式は作らない。ML-KEM (FIPS 203) だけは BCL の MLKem が
/// Android と Windows 10 で使えないので BouncyCastle を使う。それ以外は BCL 標準。
/// </summary>
internal static class CrkCrypto
{
    public const int KeySize = 32;
    public const int NonceSize = 16;
    public const int TagSize = 16;

    // HKDF の info。用途ごとに変えて鍵を分離する。
    static readonly byte[] InfoPair = "CRK-pair-v2"u8.ToArray();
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

    // ------------------------------------------------------------------
    // ペアリング (プロトコル v5): P-256 ECDH + ML-KEM-768 のハイブリッド鍵合意
    //
    // 量子計算機で破られうるのは公開鍵暗号の部分だけで、ここ (ペアリング時の鍵合意) しかない。
    // セッション確立 (HMAC-SHA256) と Control/State の暗号化 (AES-256-GCM) は共通鍵なので
    // そのままで耐量子性がある。逆に言えば、ペアリングの通信を録られて後から ECDH を
    // 解かれると PairingKey が漏れ、そこから導く全セッションが読める・偽造できる。
    //
    // ECDH を残してハイブリッドにするのは、ML-KEM の実装がまだ若いため。
    // どちらか片方が破られても、もう片方が残っていれば PairingKey は守られる。
    //
    //   PC     : ECDH 鍵ペア + ML-KEM 鍵ペアを作る。PcKeyBundle = ecdhPub(64) || ek(1184)
    //            QR には SHA-256(PcKeyBundle) だけを載せる (1248 バイトは QR に重い)
    //   Phone  : BLE で PcKeyBundle を読み、QR のハッシュと一致するか確かめてから
    //            ek へカプセル化し、自分の ECDH 鍵を作る。PhoneKeyBundle = ecdhPub(64) || ct(1088)
    //   双方   : PairingKey = HKDF(ss_mlkem || ss_ecdh,
    //                              salt = SHA-256("CRK-pair-v2" || PcKeyBundle || PhoneKeyBundle),
    //                              info = "CRK-pair-v2")
    //
    // PC の鍵がハッシュ照合で認証されるので、スマホから見た中間者は ML-KEM 込みで排除できる。
    // PC から見たスマホの認証は従来どおり 6 桁の確認コードが担う。
    // ------------------------------------------------------------------

    public const int EcdhPublicKeySize = 64;
    public const int MlKemPublicKeySize = 1184;
    public const int MlKemCiphertextSize = 1088;
    public const int MlKemSecretSize = 32;

    /// <summary>PC が BLE で配る鍵の束。ecdhPub || ML-KEM の ek。</summary>
    public const int PcKeyBundleSize = EcdhPublicKeySize + MlKemPublicKeySize;

    /// <summary>スマホが PC へ送る鍵の束。ecdhPub || ML-KEM の暗号文。</summary>
    public const int PhoneKeyBundleSize = EcdhPublicKeySize + MlKemCiphertextSize;

    /// <summary>QR に載せる PcKeyBundle のハッシュの長さ。切り詰めない。</summary>
    public const int FingerprintSize = 32;

    static readonly MLKemParameters MlKem768 = MLKemParameters.ml_kem_768;

    /// <summary>ペアリング画面を開いている間だけ PC が持つ鍵。閉じたら必ず Dispose する。</summary>
    public sealed class PcPairingKeys : IDisposable
    {
        internal PcPairingKeys(ECDiffieHellman ecdh, MLKemPrivateKeyParameters mlKem, byte[] bundle)
        {
            Ecdh = ecdh;
            MlKem = mlKem;
            Bundle = bundle;
            Fingerprint = CrkCrypto.Fingerprint(bundle);
        }

        internal ECDiffieHellman Ecdh { get; }
        internal MLKemPrivateKeyParameters MlKem { get; }

        /// <summary>BLE で配る公開情報。秘密は含まない。</summary>
        public byte[] Bundle { get; }

        /// <summary>QR に載せる SHA-256(Bundle)。</summary>
        public byte[] Fingerprint { get; }

        public void Dispose() => Ecdh.Dispose();
    }

    public static byte[] Fingerprint(byte[] pcKeyBundle) => SHA256.HashData(pcKeyBundle);

    /// <summary>PC 側: ペアリング用の鍵を作る。</summary>
    public static PcPairingKeys CreatePcPairingKeys()
    {
        var ecdh = CreateEphemeralKey();
        try
        {
            var generator = new MLKemKeyPairGenerator();
            generator.Init(new MLKemKeyGenerationParameters(new SecureRandom(), MlKem768));
            var pair = generator.GenerateKeyPair();

            byte[] ek = ((MLKemPublicKeyParameters)pair.Public).GetEncoded();
            if (ek.Length != MlKemPublicKeySize)
                throw new CryptographicException("ML-KEM の公開鍵の長さが想定と違います。");

            return new PcPairingKeys(ecdh, (MLKemPrivateKeyParameters)pair.Private,
                Concat(ExportPublicKey(ecdh), ek));
        }
        catch
        {
            ecdh.Dispose();
            throw;
        }
    }

    /// <summary>
    /// スマホ側: PC の鍵の束へカプセル化し、PairingKey と PC へ送る鍵の束を作る。
    /// **<paramref name="pcKeyBundle"/> は QR のハッシュと照合済みであること。**
    /// 照合を飛ばすと、BLE に割り込んだ相手の鍵へカプセル化してしまう。
    /// </summary>
    public static byte[] DerivePhonePairingKey(byte[] pcKeyBundle, out byte[] phoneKeyBundle)
    {
        if (pcKeyBundle is null || pcKeyBundle.Length != PcKeyBundleSize)
            throw new ArgumentException("PC の鍵の長さが不正です。", nameof(pcKeyBundle));

        // ek の係数が範囲外なら FromEncoding が例外にする (FIPS 203 の入力検査)
        var pcKem = MLKemPublicKeyParameters.FromEncoding(MlKem768, pcKeyBundle[EcdhPublicKeySize..]);
        var encapsulator = new MLKemEncapsulator(MlKem768);
        encapsulator.Init(new ParametersWithRandom(pcKem, new SecureRandom()));

        byte[] ciphertext = new byte[encapsulator.EncapsulationLength];
        byte[] kemSecret = new byte[encapsulator.SecretLength];
        byte[] ecdhSecret = null;
        try
        {
            encapsulator.Encapsulate(ciphertext, 0, ciphertext.Length, kemSecret, 0, kemSecret.Length);

            using var ecdh = CreateEphemeralKey();
            using (var peer = ImportPublicKey(pcKeyBundle.AsSpan(0, EcdhPublicKeySize)))
                ecdhSecret = ecdh.DeriveRawSecretAgreement(peer);

            phoneKeyBundle = Concat(ExportPublicKey(ecdh), ciphertext);
            return CombinePairingKey(kemSecret, ecdhSecret, pcKeyBundle, phoneKeyBundle);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kemSecret);
            if (ecdhSecret != null) CryptographicOperations.ZeroMemory(ecdhSecret);
        }
    }

    /// <summary>PC 側: スマホから届いた鍵の束を開いて PairingKey を作る。</summary>
    public static byte[] DerivePcPairingKey(PcPairingKeys keys, byte[] phoneKeyBundle)
    {
        if (keys is null) throw new ArgumentNullException(nameof(keys));
        if (phoneKeyBundle is null || phoneKeyBundle.Length != PhoneKeyBundleSize)
            throw new ArgumentException("スマホの鍵の長さが不正です。", nameof(phoneKeyBundle));

        var decapsulator = new MLKemDecapsulator(MlKem768);
        decapsulator.Init(keys.MlKem);

        // ML-KEM の復号は失敗しない (暗号文が壊れていれば別の値が出るだけ = implicit rejection)。
        // 改竄は確認コードと、その後のセッション確立の HMAC が食い違うことで表に出る。
        byte[] kemSecret = new byte[decapsulator.SecretLength];
        byte[] ecdhSecret = null;
        try
        {
            decapsulator.Decapsulate(phoneKeyBundle, EcdhPublicKeySize, MlKemCiphertextSize,
                kemSecret, 0, kemSecret.Length);

            // 曲線上に無い点を渡された場合はここで例外になる (ImportPublicKey が検証する)
            using (var peer = ImportPublicKey(phoneKeyBundle.AsSpan(0, EcdhPublicKeySize)))
                ecdhSecret = keys.Ecdh.DeriveRawSecretAgreement(peer);

            return CombinePairingKey(kemSecret, ecdhSecret, keys.Bundle, phoneKeyBundle);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kemSecret);
            if (ecdhSecret != null) CryptographicOperations.ZeroMemory(ecdhSecret);
        }
    }

    /// <summary>
    /// 2 つの共有秘密を HKDF でまとめる。salt に双方の鍵の束 (ML-KEM の ek と暗号文を含む) の
    /// ハッシュを入れ、やり取り全体に鍵を結び付ける。
    ///
    /// ECDH の生の共有秘密を取り出し、HKDF は明示的に掛ける。
    /// DeriveKeyFromHash 系は HKDF ではないので使わない。
    /// </summary>
    static byte[] CombinePairingKey(byte[] kemSecret, byte[] ecdhSecret, byte[] pcKeyBundle, byte[] phoneKeyBundle)
    {
        byte[] salt = SHA256.HashData(Concat(InfoPair, pcKeyBundle, phoneKeyBundle));
        byte[] ikm = Concat(kemSecret, ecdhSecret);
        try
        {
            return HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, KeySize, salt, InfoPair);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(ikm);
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

    // ------------------------------------------------------------------
    // Phase 5d: Control / State の暗号化
    //
    // 送信フォーマット: [counter (8B, ビッグエンディアン)][ciphertext][tag (16B)]
    // nonce (12B) = 方向タグ (4B) || counter (8B)
    //
    // **GCM は同じ鍵で同じ nonce を二度使うと鍵ごと破れる。** ここがこの実装で
    // いちばん壊してはいけないところなので、次の2つを必ず守ること。
    //   1. 方向タグでスマホ→PC と PC→スマホ を分ける。両向きが同じ鍵を使うため。
    //   2. counter は送信のたびに必ず増やす。呼び出し側で直列化すること。
    // セッション鍵は接続ごとに作り直すので、counter は接続のたびに 0 から始めてよい。
    // ------------------------------------------------------------------

    /// <summary>GCM の nonce 長。12 バイト以外を使う理由は無い。</summary>
    public const int GcmNonceSize = 12;

    /// <summary>フレーム先頭に載せる counter の長さ。</summary>
    public const int CounterSize = 8;

    /// <summary>counter と tag だけのフレーム (平文 0 バイト) の長さ。</summary>
    public const int FrameOverhead = CounterSize + TagSize;

    /// <summary>方向タグ: スマホ → PC (Control)。</summary>
    public static readonly byte[] DirectionControl = "CTRL"u8.ToArray();

    /// <summary>方向タグ: PC → スマホ (State)。</summary>
    public static readonly byte[] DirectionState = "STAT"u8.ToArray();

    /// <summary>
    /// 平文を封じてフレームにする。<paramref name="counter"/> は
    /// 同じ鍵と方向の組み合わせで二度と同じ値を渡してはいけない。
    /// </summary>
    public static byte[] Seal(byte[] key, byte[] direction, ulong counter, byte[] plaintext)
    {
        var frame = new byte[CounterSize + plaintext.Length + TagSize];
        BinaryPrimitives.WriteUInt64BigEndian(frame.AsSpan(0, CounterSize), counter);

        Span<byte> nonce = stackalloc byte[GcmNonceSize];
        BuildNonce(direction, counter, nonce);

        using var gcm = new AesGcm(key, TagSize);
        gcm.Encrypt(nonce, plaintext,
            frame.AsSpan(CounterSize, plaintext.Length),
            frame.AsSpan(CounterSize + plaintext.Length, TagSize));
        return frame;
    }

    /// <summary>
    /// フレームを開く。タグが合わなければ false。
    /// **リプレイの拒否はここではやらない。** 呼び出し側が
    /// <paramref name="counter"/> を直前の値と比べて、増えていなければ捨てること。
    /// </summary>
    public static bool TryOpen(byte[] key, byte[] direction, byte[] frame,
                               out byte[] plaintext, out ulong counter)
    {
        plaintext = null;
        counter = 0;
        if (key is null || frame is null || frame.Length < FrameOverhead) return false;

        counter = BinaryPrimitives.ReadUInt64BigEndian(frame.AsSpan(0, CounterSize));

        Span<byte> nonce = stackalloc byte[GcmNonceSize];
        BuildNonce(direction, counter, nonce);

        int bodyLength = frame.Length - FrameOverhead;
        var opened = new byte[bodyLength];
        try
        {
            using var gcm = new AesGcm(key, TagSize);
            gcm.Decrypt(nonce,
                frame.AsSpan(CounterSize, bodyLength),
                frame.AsSpan(CounterSize + bodyLength, TagSize),
                opened);
        }
        catch (CryptographicException)
        {
            // タグが合わない = 改竄されたか、鍵が違うか、counter を書き換えられた
            return false;
        }

        plaintext = opened;
        return true;
    }

    static void BuildNonce(byte[] direction, ulong counter, Span<byte> nonce)
    {
        direction.CopyTo(nonce);
        BinaryPrimitives.WriteUInt64BigEndian(nonce[DirectionControl.Length..], counter);
    }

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
            // ペアリング (v5) の両側をこの端末の上で通す。BouncyCastle の ML-KEM が
            // トリミングや AOT で壊れていないかを実機で確かめるためのもの。
            using var pc = CreatePcPairingKeys();
            byte[] k1 = DerivePhonePairingKey(pc.Bundle, out byte[] phoneBundle);
            byte[] k2 = DerivePcPairingKey(pc, phoneBundle);
            report.Append($"ECDH+ML-KEM-768+HKDF={(FixedTimeEquals(k1, k2) ? "OK" : "NG")} ");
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
