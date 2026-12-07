namespace Phone.Ble.Security;

/// <summary>
/// ペアリング QR に載る文字列の解析。
/// PC 側 (CustomRemoteKey/Ble/Security/PairingQr.cs) と必ず揃えること。
///
///   CRK2:&lt;base64(SHA-256(PcKeyBundle))&gt;:&lt;BLEアドレスの16進12桁&gt;
///
/// v5 (CRK2) から、鍵そのものではなく PC の鍵の束 (ECDH 公開鍵 || ML-KEM の公開鍵) の
/// ハッシュが載る。鍵の本体は BLE で受け取り、このハッシュと照合してから使う。
/// </summary>
internal static class PairingQr
{
    public const string Prefix = "CRK2";

    /// <summary>v4 までの PC が出す QR。ECDH だけの方式なので受け付けない。</summary>
    const string LegacyPrefix = "CRK1";

    /// <summary>
    /// QR の中身を解析する。想定外の文字列を読んでも落ちないよう、
    /// 例外ではなく false を返す。
    /// </summary>
    public static bool TryParse(string text, out byte[] fingerprint, out string bleAddress, out string error)
    {
        fingerprint = null;
        bleAddress = null;
        error = null;

        if (string.IsNullOrWhiteSpace(text))
        {
            error = "QR が空です。";
            return false;
        }

        var parts = text.Trim().Split(':');
        if (parts.Length == 3 && parts[0] == LegacyPrefix)
        {
            error = "PC のアプリが古い版です。PC とスマホの両方のアプリを最新にしてください。";
            return false;
        }

        if (parts.Length != 3 || parts[0] != Prefix)
        {
            error = "このアプリのペアリング QR ではありません。";
            return false;
        }

        try
        {
            fingerprint = Convert.FromBase64String(parts[1]);
        }
        catch (FormatException)
        {
            error = "鍵のハッシュを読み取れませんでした。";
            return false;
        }

        if (fingerprint.Length != CrkCrypto.FingerprintSize)
        {
            error = $"鍵のハッシュの長さが不正です ({fingerprint.Length} バイト)。";
            fingerprint = null;
            return false;
        }

        if (parts[2].Length != 12 || !IsHex(parts[2]))
        {
            error = "BLE アドレスの書式が不正です。";
            fingerprint = null;
            return false;
        }

        bleAddress = parts[2].ToUpperInvariant();
        return true;
    }

    static bool IsHex(string text)
    {
        foreach (char c in text)
        {
            bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!ok) return false;
        }
        return true;
    }

    /// <summary>
    /// 16進12桁の BLE アドレスを Plugin.BLE のデバイス ID に変換する。
    ///
    /// Plugin.BLE の Android 実装は MAC アドレスの 6 バイトを Guid の末尾 6 バイトに
    /// 置いた値をデバイス ID にしている。同じ規則で組めば、スキャンせずに
    /// ConnectToKnownDeviceAsync で直接繋げる。
    /// iOS の ID は端末ごとに割り振られる別物なので、この変換は使えない。
    /// </summary>
    public static Guid? ToDeviceId(string bleAddress)
    {
#if ANDROID
        if (string.IsNullOrEmpty(bleAddress) || bleAddress.Length != 12) return null;

        var bytes = new byte[16];
        for (int i = 0; i < 6; i++)
            bytes[10 + i] = Convert.ToByte(bleAddress.Substring(i * 2, 2), 16);
        return new Guid(bytes);
#else
        return null;
#endif
    }

    public static string ToDisplay(string hex)
    {
        if (string.IsNullOrEmpty(hex) || hex.Length != 12) return hex;
        return string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)));
    }
}
