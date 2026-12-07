using System.Security.Cryptography;
using Pc = CustomRemoteKey.Ble.Security;
using Ph = Phone.Ble.Security;

int passed = 0, failed = 0, skipped = 0;
void Test(string name, Action test)
{
    try { test(); passed++; Console.WriteLine("PASS " + name); }
    catch (SkipException ex) { skipped++; Console.WriteLine("SKIP " + name + ": " + ex.Message); }
    catch (Exception ex) { failed++; Console.WriteLine("FAIL " + name + ": " + ex.Message); }
}
void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
void Throws<T>(Action action, string message) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new Exception(message);
}

byte[] InfoPair = "CRK-pair-v2"u8.ToArray();

// ----------------------------------------------------------------------
// 鍵合意
// ----------------------------------------------------------------------

Test("PC の鍵 → スマホがカプセル化 → PC が開く で同じ PairingKey と確認コードになる", () =>
{
    using var pc = Pc.CrkCrypto.CreatePcPairingKeys();
    Assert(pc.Bundle.Length == Pc.CrkCrypto.PcKeyBundleSize, "PC の鍵の束の長さ");

    byte[] phoneKey = Ph.CrkCrypto.DerivePhonePairingKey(pc.Bundle, out byte[] phoneBundle);
    Assert(phoneBundle.Length == Ph.CrkCrypto.PhoneKeyBundleSize, "スマホの鍵の束の長さ");

    byte[] pcKey = Pc.CrkCrypto.DerivePcPairingKey(pc, phoneBundle);
    Assert(pcKey.Length == 32, "鍵長");
    Assert(pcKey.AsSpan().SequenceEqual(phoneKey), "PairingKey が一致しない");
    Assert(Pc.CrkCrypto.DeriveConfirmCode(pcKey) == Ph.CrkCrypto.DeriveConfirmCode(phoneKey), "確認コードが一致しない");
});

Test("スマホ側の実装で作った PC 鍵とも噛み合う (両ファイルの同期確認)", () =>
{
    using var pc = Ph.CrkCrypto.CreatePcPairingKeys();
    byte[] k1 = Pc.CrkCrypto.DerivePhonePairingKey(pc.Bundle, out byte[] phoneBundle);
    byte[] k2 = Ph.CrkCrypto.DerivePcPairingKey(pc, phoneBundle);
    Assert(k1.AsSpan().SequenceEqual(k2), "PairingKey が一致しない");
});

Test("毎回違う鍵になる (エフェメラル)", () =>
{
    using var pc = Pc.CrkCrypto.CreatePcPairingKeys();
    byte[] a = Ph.CrkCrypto.DerivePhonePairingKey(pc.Bundle, out _);
    byte[] b = Ph.CrkCrypto.DerivePhonePairingKey(pc.Bundle, out _);
    Assert(!a.AsSpan().SequenceEqual(b), "同じ PC 鍵へのペアリングで同じ鍵が出た");
});

Test("Windows CNG の ML-KEM-768 で作った暗号文と、仕様どおりの HKDF で PC と同じ鍵になる", () =>
{
    if (!MLKem.IsSupported) throw new SkipException("この OS では BCL の MLKem が使えない");

    using var pc = Pc.CrkCrypto.CreatePcPairingKeys();
    byte[] pcEcdhPub = pc.Bundle[..64];
    byte[] ek = pc.Bundle[64..];

    // スマホ役を BouncyCastle ではなく Windows の実装でやる (別実装との相互運用 = FIPS 203 準拠の確認)
    using var cng = MLKem.ImportEncapsulationKey(MLKemAlgorithm.MLKem768, ek);
    cng.Encapsulate(out byte[] ciphertext, out byte[] kemSecret);

    using var ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
    var q = ecdh.PublicKey.ExportParameters().Q;
    byte[] phoneEcdhPub = [.. q.X!, .. q.Y!];
    using var pcEcdh = ECDiffieHellman.Create(new ECParameters
    {
        Curve = ECCurve.NamedCurves.nistP256,
        Q = new ECPoint { X = pcEcdhPub[..32], Y = pcEcdhPub[32..] },
    });
    byte[] ecdhSecret = ecdh.DeriveRawSecretAgreement(pcEcdh.PublicKey);

    byte[] phoneBundle = [.. phoneEcdhPub, .. ciphertext];
    byte[] salt = SHA256.HashData([.. InfoPair, .. pc.Bundle, .. phoneBundle]);
    byte[] expected = HKDF.DeriveKey(HashAlgorithmName.SHA256, [.. kemSecret, .. ecdhSecret], 32, salt, InfoPair);

    Assert(Pc.CrkCrypto.DerivePcPairingKey(pc, phoneBundle).AsSpan().SequenceEqual(expected),
        "Goal.md の式で計算した PairingKey と一致しない");
});

Test("同じ seed から BouncyCastle と Windows CNG が同じ ML-KEM 公開鍵を作り、互いの暗号文を開ける", () =>
{
    if (!MLKem.IsSupported) throw new SkipException("この OS では BCL の MLKem が使えない");

    var p = Org.BouncyCastle.Crypto.Parameters.MLKemParameters.ml_kem_768;
    for (int i = 0; i < 20; i++)
    {
        byte[] seed = RandomNumberGenerator.GetBytes(64);
        var bc = Org.BouncyCastle.Crypto.Parameters.MLKemPrivateKeyParameters.FromSeed(p, seed);
        using var cng = MLKem.ImportPrivateSeed(MLKemAlgorithm.MLKem768, seed);
        Assert(bc.GetPublicKeyEncoded().AsSpan().SequenceEqual(cng.ExportEncapsulationKey()), "公開鍵が違う");

        cng.Encapsulate(out byte[] ct, out byte[] ss);
        var dec = new Org.BouncyCastle.Crypto.Kems.MLKemDecapsulator(p);
        dec.Init(bc);
        byte[] opened = new byte[32];
        dec.Decapsulate(ct, 0, ct.Length, opened, 0, 32);
        Assert(opened.AsSpan().SequenceEqual(ss), "BouncyCastle が CNG の暗号文を開けない");

        var enc = new Org.BouncyCastle.Crypto.Kems.MLKemEncapsulator(p);
        enc.Init(bc.GetPublicKey());
        byte[] ct2 = new byte[enc.EncapsulationLength], ss2 = new byte[enc.SecretLength];
        enc.Encapsulate(ct2, 0, ct2.Length, ss2, 0, ss2.Length);
        Assert(cng.Decapsulate(ct2).AsSpan().SequenceEqual(ss2), "CNG が BouncyCastle の暗号文を開けない");
    }
});

Test("暗号文を 1 ビット改竄すると例外ではなく別の鍵になる (確認コードで気付ける)", () =>
{
    using var pc = Pc.CrkCrypto.CreatePcPairingKeys();
    byte[] phoneKey = Ph.CrkCrypto.DerivePhonePairingKey(pc.Bundle, out byte[] phoneBundle);
    phoneBundle[64 + 100] ^= 0x01;
    byte[] pcKey = Pc.CrkCrypto.DerivePcPairingKey(pc, phoneBundle);
    Assert(!pcKey.AsSpan().SequenceEqual(phoneKey), "改竄しても同じ鍵になった");
});

Test("スマホの ECDH 公開鍵が曲線上に無ければ PC は拒否する", () =>
{
    using var pc = Pc.CrkCrypto.CreatePcPairingKeys();
    Ph.CrkCrypto.DerivePhonePairingKey(pc.Bundle, out byte[] phoneBundle);
    phoneBundle[10] ^= 0x01;
    // 例外の型は OS 次第 (Windows CNG は PlatformNotSupportedException を投げる)。
    // AddDevice はどの例外でも PairBadRequest にするので、型は問わない。
    Throws<Exception>(() => Pc.CrkCrypto.DerivePcPairingKey(pc, phoneBundle), "不正な点を受け入れた");
});

Test("係数が範囲外の ML-KEM 公開鍵はスマホが拒否する (FIPS 203 の入力検査)", () =>
{
    using var pc = Pc.CrkCrypto.CreatePcPairingKeys();
    byte[] bad = (byte[])pc.Bundle.Clone();
    Array.Fill(bad, (byte)0xFF, 64, 384);
    Throws<ArgumentException>(() => Ph.CrkCrypto.DerivePhonePairingKey(bad, out _), "不正な ek を受け入れた");
});

Test("長さの違う鍵の束は両側で拒否する", () =>
{
    using var pc = Pc.CrkCrypto.CreatePcPairingKeys();
    Throws<ArgumentException>(() => Ph.CrkCrypto.DerivePhonePairingKey(pc.Bundle[..^1], out _), "短い PC 鍵");
    Throws<ArgumentException>(() => Pc.CrkCrypto.DerivePcPairingKey(pc, new byte[Pc.CrkCrypto.PhoneKeyBundleSize + 1]), "長いスマホ鍵");
});

Test("鍵の束を 1 バイトでも差し替えると QR のハッシュと合わない", () =>
{
    using var pc = Pc.CrkCrypto.CreatePcPairingKeys();
    using var attacker = Pc.CrkCrypto.CreatePcPairingKeys();
    Assert(Ph.CrkCrypto.FixedTimeEquals(Ph.CrkCrypto.Fingerprint(pc.Bundle), pc.Fingerprint), "本物が一致しない");
    Assert(!Ph.CrkCrypto.FixedTimeEquals(Ph.CrkCrypto.Fingerprint(attacker.Bundle), pc.Fingerprint), "別の鍵が一致した");

    // ECDH 部分は本物のまま、ML-KEM 部分だけ差し替える (ハイブリッドの片側だけ割り込む攻撃)
    byte[] mixed = [.. pc.Bundle[..64], .. attacker.Bundle[64..]];
    Assert(!Ph.CrkCrypto.FixedTimeEquals(Ph.CrkCrypto.Fingerprint(mixed), pc.Fingerprint), "ML-KEM だけの差し替えが通った");
});

Test("セッション確立と AES-GCM は変わらず動く", () =>
{
    using var pc = Pc.CrkCrypto.CreatePcPairingKeys();
    byte[] key = Ph.CrkCrypto.DerivePhonePairingKey(pc.Bundle, out byte[] phoneBundle);
    byte[] nc = Ph.CrkCrypto.RandomBytes(16), ns = Pc.CrkCrypto.RandomBytes(16);
    byte[] s1 = Ph.CrkCrypto.DeriveSessionKey(key, nc, ns);
    byte[] s2 = Pc.CrkCrypto.DeriveSessionKey(Pc.CrkCrypto.DerivePcPairingKey(pc, phoneBundle), nc, ns);
    Assert(s1.AsSpan().SequenceEqual(s2), "セッション鍵が一致しない");

    byte[] frame = Ph.CrkCrypto.Seal(s1, Ph.CrkCrypto.DirectionControl, 1, [1, 2, 3, 4]);
    Assert(Pc.CrkCrypto.TryOpen(s2, Pc.CrkCrypto.DirectionControl, frame, out byte[] plain, out ulong counter)
           && counter == 1 && plain.SequenceEqual(new byte[] { 1, 2, 3, 4 }), "Control が開けない");
});

// ----------------------------------------------------------------------
// QR
// ----------------------------------------------------------------------

Test("CRK2 の QR を PC が作りスマホが読める", () =>
{
    byte[] fp = RandomNumberGenerator.GetBytes(32);
    string qr = Pc.PairingQr.Build(fp, 0x1234_5678_9ABCUL);
    Assert(qr.StartsWith("CRK2:"), "接頭辞");
    Assert(Ph.PairingQr.TryParse(qr, out byte[] parsed, out string address, out string error), error);
    Assert(parsed.AsSpan().SequenceEqual(fp), "ハッシュが違う");
    Assert(address == "123456789ABC", "アドレスが違う: " + address);
});

Test("旧方式 (CRK1) の QR は更新を促して拒否する", () =>
{
    string legacy = "CRK1:" + Convert.ToBase64String(new byte[64]) + ":123456789ABC";
    Assert(!Ph.PairingQr.TryParse(legacy, out _, out _, out string error), "受け入れた");
    Assert(error.Contains("古い"), "理由が更新の案内になっていない: " + error);
});

Test("ハッシュの長さが違う QR は拒否する", () =>
{
    string shortQr = "CRK2:" + Convert.ToBase64String(new byte[16]) + ":123456789ABC";
    Assert(!Ph.PairingQr.TryParse(shortQr, out _, out _, out _), "16 バイトのハッシュを受け入れた");
    Throws<ArgumentException>(() => Pc.PairingQr.Build(new byte[16], 1), "PC が短いハッシュで QR を作った");
});

// ----------------------------------------------------------------------
// 分割転送
// ----------------------------------------------------------------------

int[] mtus = [23, 24, 100, 185, 247, 517, 1000];

Test("断片は MTU-3 と ATT の上限 512 を超えない", () =>
{
    foreach (int mtu in mtus)
    {
        int pc = Pc.PairingTransfer.ChunkCapacity(mtu), phone = Ph.PairingTransfer.ChunkCapacity(mtu);
        Assert(pc == phone, $"MTU {mtu}: PC {pc} / スマホ {phone} で食い違う");
        int frame = pc + Pc.PairingTransfer.ChunkHeaderSize;
        Assert(frame <= mtu - 3 && frame <= 512, $"MTU {mtu}: 枠 {frame} バイトが載らない");
    }
});

Test("PC の鍵の束を各 MTU でスマホが読み切れる", () =>
{
    using var keys = Pc.CrkCrypto.CreatePcPairingKeys();
    foreach (int mtu in mtus)
    {
        var bundle = new byte[Pc.CrkCrypto.PcKeyBundleSize];
        int received = 0, rounds = 0;
        while (received < bundle.Length)
        {
            byte[] request = Ph.PairingTransfer.KeyRead(received);
            Assert(Pc.PairingTransfer.TryParseKeyRead(request, out int offset) && offset == received, "要求が読めない");
            byte[] frame = Pc.PairingTransfer.BuildKeyChunk(keys.Bundle, offset, Pc.PairingTransfer.ChunkCapacity(mtu));
            Assert(Ph.PairingTransfer.TryParseKeyChunk(frame, received, bundle.Length, out byte[] chunk), "断片が読めない");
            chunk.CopyTo(bundle, received);
            received += chunk.Length;
            Assert(++rounds < 200, "終わらない");
        }
        Assert(bundle.AsSpan().SequenceEqual(keys.Bundle), $"MTU {mtu}: 中身が違う");
    }
});

Test("応答の offset が要求と違えばスマホは受け取らない", () =>
{
    byte[] source = new byte[Pc.CrkCrypto.PcKeyBundleSize];
    byte[] frame = Pc.PairingTransfer.BuildKeyChunk(source, 240, 240);
    Assert(!Ph.PairingTransfer.TryParseKeyChunk(frame, 0, source.Length, out _), "別の offset の断片を受け取った");
    Assert(!Ph.PairingTransfer.TryParseKeyChunk(frame, 240, source.Length - 1, out _), "total の違う断片を受け取った");
    Assert(Pc.PairingTransfer.BuildKeyChunk(source, source.Length, 240) == null, "範囲外の要求に答えた");
});

Test("スマホの鍵の束と端末名を各 MTU で PC が組み立て直せる", () =>
{
    using var keys = Pc.CrkCrypto.CreatePcPairingKeys();
    Ph.CrkCrypto.DerivePhonePairingKey(keys.Bundle, out byte[] phoneBundle);
    byte[] name = "Pixel 7a テスト端末"u8.ToArray();
    byte[] payload = [.. phoneBundle, .. name];

    foreach (int mtu in mtus)
    {
        var assembler = new Pc.PairingUploadAssembler(Pc.PairingTransfer.MinUploadLength, Pc.PairingTransfer.MaxUploadLength);
        int offset = 0;
        while (true)
        {
            byte[] frame = Ph.PairingTransfer.Upload(payload, offset, Ph.PairingTransfer.ChunkCapacity(mtu));
            Assert(frame.Length <= mtu - 3, $"MTU {mtu}: 送信枠が載らない");
            Assert(Pc.PairingTransfer.TryParseUpload(frame, out int o, out int t, out byte[] c), "断片が読めない");
            var result = assembler.Accept(o, t, c);
            int next = offset + frame.Length - Ph.PairingTransfer.ChunkHeaderSize;
            if (result == Pc.PairingUploadAssembler.Result.Complete)
            {
                Assert(next == payload.Length, "早すぎる完了");
                Assert(assembler.Completed.AsSpan().SequenceEqual(payload), "中身が違う");
                Assert(Pc.PairingTransfer.ExtractDeviceName(assembler.Completed) == "Pixel 7a テスト端末", "端末名");
                break;
            }
            Assert(result == Pc.PairingUploadAssembler.Result.Partial, $"MTU {mtu}: 拒否された");
            Assert(Ph.PairingTransfer.TryParseUploadAck(Pc.PairingTransfer.BuildUploadAck(assembler.Received), out int acked)
                   && acked == next, "ACK の offset が違う");
            offset = next;
        }
    }
});

Test("組み立て直しは不正な断片を拒否して途中経過を捨てる", () =>
{
    const int Min = Pc.PairingTransfer.MinUploadLength, Max = Pc.PairingTransfer.MaxUploadLength;
    var a = new Pc.PairingUploadAssembler(Min, Max);
    byte[] c = new byte[100];

    Assert(a.Accept(100, Min, c) == Pc.PairingUploadAssembler.Result.Rejected, "始まりの無い続きを受けた");
    Assert(a.Accept(0, Min - 1, c) == Pc.PairingUploadAssembler.Result.Rejected, "短すぎる total を受けた");
    Assert(a.Accept(0, Max + 1, c) == Pc.PairingUploadAssembler.Result.Rejected, "長すぎる total を受けた");
    Assert(a.Accept(0, Min, Array.Empty<byte>()) == Pc.PairingUploadAssembler.Result.Rejected, "空の断片を受けた");

    Assert(a.Accept(0, Min, c) == Pc.PairingUploadAssembler.Result.Partial, "正しい始まり");
    Assert(a.Accept(200, Min, c) == Pc.PairingUploadAssembler.Result.Rejected, "飛ばした offset を受けた");
    Assert(a.Accept(100, Min, c) == Pc.PairingUploadAssembler.Result.Rejected, "拒否後に続きを受けた (途中経過が残っている)");

    Assert(a.Accept(0, Min, c) == Pc.PairingUploadAssembler.Result.Partial, "やり直し");
    Assert(a.Accept(0, Min, c) == Pc.PairingUploadAssembler.Result.Partial, "offset 0 で始め直せない");
    Assert(a.Accept(100, Min + 1, c) == Pc.PairingUploadAssembler.Result.Rejected, "途中で total が変わった");

    Assert(a.Accept(0, Min, c) == Pc.PairingUploadAssembler.Result.Partial, "やり直し 2");
    Assert(a.Accept(50, Min, c) == Pc.PairingUploadAssembler.Result.Rejected, "重複 (巻き戻し) を受けた");

    Assert(a.Accept(0, Min, c) == Pc.PairingUploadAssembler.Result.Partial, "やり直し 3");
    Assert(a.Accept(100, Min, new byte[Min]) == Pc.PairingUploadAssembler.Result.Rejected, "total を超える断片を受けた");

    Assert(!Pc.PairingTransfer.TryParseUpload([Pc.PairingTransfer.OpUpload, 0, 0, 4], out _, out _, out _), "ヘッダの欠けた枠を読んだ");
    Assert(!Pc.PairingTransfer.TryParseKeyRead([Pc.PairingTransfer.OpKeyRead, 0], out _), "短い要求を読んだ");
});

Console.WriteLine($"{passed} passed, {failed} failed, {skipped} skipped");
return failed == 0 ? 0 : 1;

sealed class SkipException(string message) : Exception(message);
