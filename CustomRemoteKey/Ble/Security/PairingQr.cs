using System;

namespace CustomRemoteKey.Ble.Security
{
    /// <summary>
    /// ペアリング QR に載せる文字列の書式。
    /// スマホ側 (Phone/Ble/Security/PairingQr.cs) と必ず揃えること。
    ///
    ///   CRK1:&lt;base64(pubX||pubY)&gt;:&lt;BLEアドレスの16進12桁&gt;
    ///
    /// BLE アドレスを載せるのは、Windows がアドバタイズにカスタムサービスの UUID を
    /// 載せないため、スマホ側が Service UUID でスキャンしても PC を見つけられないから。
    /// アドレスが分かればスキャンを飛ばして直接繋げる。
    /// </summary>
    internal static class PairingQr
    {
        public const string Prefix = "CRK1";

        public static string Build(byte[] publicKey, ulong bluetoothAddress)
        {
            if (publicKey == null || publicKey.Length != CrkProtocol.PublicKeySize)
                throw new ArgumentException("公開鍵の長さが不正です。", nameof(publicKey));

            return string.Format("{0}:{1}:{2}",
                Prefix, Convert.ToBase64String(publicKey), FormatAddress(bluetoothAddress));
        }

        /// <summary>下位 48bit を 16 進 12 桁で表す。区切り記号は入れない。</summary>
        public static string FormatAddress(ulong bluetoothAddress) =>
            (bluetoothAddress & 0xFFFFFFFFFFFF).ToString("X12");

        /// <summary>ログや設定ファイルで読みやすいコロン区切りの形。</summary>
        public static string ToDisplayAddress(string hex)
        {
            if (string.IsNullOrEmpty(hex) || hex.Length != 12) return hex;

            var parts = new string[6];
            for (int i = 0; i < 6; i++) parts[i] = hex.Substring(i * 2, 2);
            return string.Join(":", parts);
        }
    }
}
