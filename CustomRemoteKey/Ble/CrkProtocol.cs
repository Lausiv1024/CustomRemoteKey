using System;

namespace CustomRemoteKey.Ble
{
    /// <summary>
    /// Goal.md で定義した BLE プロトコルの定数。
    /// スマホ側 (Phone/Ble/CrkProtocol.cs) と揃える必要がある。
    /// </summary>
    internal static class CrkProtocol
    {
        public static readonly Guid ServiceUuid = new Guid("074a67bf-6c46-4d99-b802-6f5e15bceaba");
        public static readonly Guid AuthUuid = new Guid("0985bbbe-c3de-4951-af0f-15fb45a83fc4");
        public static readonly Guid ControlUuid = new Guid("abd9d14b-2cd2-40d6-b6b0-aab888f87564");
        public static readonly Guid StateUuid = new Guid("efb7067d-ae62-4585-a95d-4df358b5510a");
        public static readonly Guid InfoUuid = new Guid("49f804bc-a591-4948-b0c5-803fa120a807");

        // ------------------------------------------------------------------
        // Auth opcode (Central <-> Peripheral)
        // ------------------------------------------------------------------

        /// <summary>
        /// ペアリング要求 (Phone -> PC, Write)。
        ///   [0] opcode / [1..64] スマホの ECDH 公開鍵 (X||Y) / [65..] 端末名 (UTF-8, 任意)
        ///
        /// 端末名は PC 側の登録名の初期値にするだけのもので、この時点では未認証。
        /// ユーザーが確認コードを照合する画面で書き換えられる。
        /// </summary>
        public const byte OpPairRequest = 0x01;

        /// <summary>
        /// ペアリング応答 (PC -> Phone, Notify)。
        ///   [0] opcode / [1] status / [2..17] デバイスID (status が PairOk のときのみ)
        ///
        /// デバイスIDは PC が採番する。Phase 5c の HELLO でスマホがこれを名乗り、
        /// PC はどの PairingKey で検証すべきかを引ける。
        /// </summary>
        public const byte OpPairResponse = 0x02;

        // PairResponse の status
        public const byte PairOk = 0x00;
        public const byte PairNotPairing = 0x01;   // PC がペアリング画面を開いていない
        public const byte PairBadRequest = 0x02;   // 長さ不足・公開鍵が曲線上にない など

        /// <summary>P-256 の公開鍵を X||Y の生バイトで扱うときの長さ。</summary>
        public const int PublicKeySize = 64;

        /// <summary>ペアリング要求の最小長。opcode + 公開鍵。</summary>
        public const int PairRequestMinLength = 1 + PublicKeySize;

        public static byte[] PairResponse(byte status) => new byte[] { OpPairResponse, status };

        public static byte[] PairResponse(byte status, Guid deviceId)
        {
            var payload = new byte[2 + 16];
            payload[0] = OpPairResponse;
            payload[1] = status;
            deviceId.ToByteArray().CopyTo(payload, 2);
            return payload;
        }

        // ------------------------------------------------------------------
        // Control opcode (Central -> Peripheral)
        // ------------------------------------------------------------------
        public const byte OpButton = 0x01;
        public const byte OpProfile = 0x02;
        public const byte OpAnalog = 0x03;

        /// <summary>
        /// レイアウトの再送要求。接続直後にスマホから送られる。
        ///
        /// Windows の SubscribedClientsChanged は、スマホが異常終了しても 0 にならず、
        /// 再購読でも発火しないことがある (古い購読が残る)。購読の検知に頼ると
        /// 再接続時にレイアウトが飛ばないので、要求ベースにしている。
        /// </summary>
        public const byte OpRequestLayout = 0x05;

        // State opcode (Peripheral -> Central)
        public const byte OpLayoutBegin = 0x10;
        public const byte OpButtonLabel = 0x11;
        public const byte OpLayoutEnd = 0x12;
        public const byte OpProfileChanged = 0x13;
        public const byte OpError = 0x14;

        public const int ProtocolVersion = 1;

        /// <summary>
        /// ラベルの最大バイト数。スマホ側は接続時に MTU 247 を要求するので余裕はあるが、
        /// 交渉に失敗した場合に備えて控えめにしておく。
        /// TODO Phase 6: これを超える長さはフラグメント分割して送る。
        /// </summary>
        public const int MaxLabelBytes = 64;

        /// <summary>
        /// レイアウト送信の開始。スマホ側はこれを受けたら該当プロファイルの
        /// ラベルを一旦破棄する。空ラベルは送らないので、この破棄が無いと
        /// 消したはずのラベルが残ってしまう。
        ///   [0] opcode / [1] profile / [2] cols / [3] rows / [4] sliderCount
        /// </summary>
        public static byte[] LayoutBegin(int profile, int cols, int rows, int sliderCount) =>
            new byte[] { OpLayoutBegin, (byte)profile, (byte)cols, (byte)rows, (byte)sliderCount };

        /// <summary>レイアウト送信の終了。スマホ側はここで画面に反映する。</summary>
        public static byte[] LayoutEnd(int profile) =>
            new byte[] { OpLayoutEnd, (byte)profile };

        /// <summary>
        /// State の ButtonLabel フレームを組み立てる。
        ///   [0] opcode / [1] profile / [2] buttonId / [3..] UTF-8 のラベル
        /// </summary>
        public static byte[] ButtonLabel(int profile, int buttonId, string label)
        {
            byte[] text = EncodeLabel(label, MaxLabelBytes);
            var payload = new byte[3 + text.Length];
            payload[0] = OpButtonLabel;
            payload[1] = (byte)profile;
            payload[2] = (byte)buttonId;
            Array.Copy(text, 0, payload, 3, text.Length);
            return payload;
        }

        static byte[] EncodeLabel(string label, int maxBytes)
        {
            if (string.IsNullOrEmpty(label)) return new byte[0];

            var encoding = System.Text.Encoding.UTF8;
            if (encoding.GetByteCount(label) <= maxBytes)
                return encoding.GetBytes(label);

            // UTF-8 のマルチバイト文字の途中で切らないよう、文字単位で詰める
            int chars = label.Length;
            while (chars > 0 && encoding.GetByteCount(label.Substring(0, chars)) > maxBytes)
                chars--;
            return encoding.GetBytes(label.Substring(0, chars));
        }
    }
}
