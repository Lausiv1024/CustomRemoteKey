using System;

namespace CustomRemoteKey.Ble.Security
{
    /// <summary>
    /// ペアリング QR に載せる文字列の書式。
    /// スマホ側 (Phone/Ble/Security/PairingQr.cs) と必ず揃えること。
    ///
    ///   CRK2:&lt;base64(SHA-256(PcKeyBundle))&gt;:&lt;BLEアドレスの16進12桁&gt;
    ///
    /// v5 (CRK2) から、鍵そのものではなく鍵の束 (ECDH 公開鍵 || ML-KEM の公開鍵) の
    /// ハッシュを載せる。ML-KEM の公開鍵は 1184 バイトあり、QR に載せると細かすぎて
    /// 画面越しに読みにくくなるため。鍵の本体は BLE で運び、スマホがこのハッシュで照合する。
    /// ハッシュは 32 バイト全部を載せる (切り詰めると照合の強さが落ちる)。
    ///
    /// BLE アドレスを載せるのは、Windows がアドバタイズにカスタムサービスの UUID を
    /// 載せないため、スマホ側が Service UUID でスキャンしても PC を見つけられないから。
    /// アドレスが分かればスキャンを飛ばして直接繋げる。
    /// </summary>
    internal static class PairingQr
    {
        public const string Prefix = "CRK2";

        public static string Build(byte[] fingerprint, ulong bluetoothAddress)
        {
            if (fingerprint == null || fingerprint.Length != CrkCrypto.FingerprintSize)
                throw new ArgumentException("鍵のハッシュの長さが不正です。", nameof(fingerprint));

            return string.Format("{0}:{1}:{2}",
                Prefix, Convert.ToBase64String(fingerprint), FormatAddress(bluetoothAddress));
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
