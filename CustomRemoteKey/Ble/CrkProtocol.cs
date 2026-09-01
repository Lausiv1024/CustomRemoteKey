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

        // Control opcode (Central -> Peripheral)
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
