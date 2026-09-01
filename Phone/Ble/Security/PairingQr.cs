namespace Phone.Ble.Security;

/// <summary>
/// ペアリング QR に載る文字列の解析。
/// PC 側 (CustomRemoteKey/Ble/Security/PairingQr.cs) と必ず揃えること。
///
///   CRK1:&lt;base64(pubX||pubY)&gt;:&lt;BLEアドレスの16進12桁&gt;
/// </summary>
internal static class PairingQr
{
    public const string Prefix = "CRK1";

    /// <summary>
    /// QR の中身を解析する。想定外の文字列を読んでも落ちないよう、
    /// 例外ではなく false を返す。
    /// </summary>
    public static bool TryParse(string text, out byte[] publicKey, out string bleAddress, out string error)
    {
        publicKey = null;
        bleAddress = null;
        error = null;

        if (string.IsNullOrWhiteSpace(text))
        {
            error = "QR が空です。";
            return false;
        }

        var parts = text.Trim().Split(':');
        if (parts.Length != 3 || parts[0] != Prefix)
        {
            error = "このアプリのペアリング QR ではありません。";
            return false;
        }

        try
        {
            publicKey = Convert.FromBase64String(parts[1]);
        }
        catch (FormatException)
        {
            error = "公開鍵を読み取れませんでした。";
            return false;
        }

        if (publicKey.Length != CrkProtocol.PublicKeySize)
        {
            error = $"公開鍵の長さが不正です ({publicKey.Length} バイト)。";
            publicKey = null;
            return false;
        }

        if (parts[2].Length != 12 || !IsHex(parts[2]))
        {
            error = "BLE アドレスの書式が不正です。";
            publicKey = null;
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
