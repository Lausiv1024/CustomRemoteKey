using System;
using CustomRemoteKey.Ble.Security;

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
        /// v4 までのペアリング要求 (ECDH の公開鍵だけを 1 回で送る形)。**v5 で廃止。**
        /// 来たら <see cref="PairUnsupported"/> で断る。ECDH だけの鍵合意は
        /// 量子計算機で解かれうるので、受け付ける経路を残さない。
        /// </summary>
        public const byte OpPairRequestV1 = 0x01;

        /// <summary>
        /// ペアリング応答 (PC -> Phone, Notify)。
        ///   [0] opcode / [1] status / [2..17] デバイスID (status が PairOk のときのみ)
        ///
        /// デバイスIDは PC が採番する。Phase 5c の HELLO でスマホがこれを名乗り、
        /// PC はどの PairingKey で検証すべきかを引ける。
        /// v5 では、スマホの鍵の束の最後の断片 (0x0A) への応答としてこれが返る。
        /// 途中で失敗したときも、どの手順の応答待ちであってもこれで返す。
        /// </summary>
        public const byte OpPairResponse = 0x02;

        // PairResponse の status
        public const byte PairOk = 0x00;
        public const byte PairNotPairing = 0x01;   // PC がペアリング画面を開いていない
        public const byte PairBadRequest = 0x02;   // 長さ不足・公開鍵が曲線上にない・断片の順序違い など
        public const byte PairUnsupported = 0x03;  // 廃止した v1 のペアリング要求

        // ------------------------------------------------------------------
        // ペアリング v5 (ECDH + ML-KEM-768)。鍵が 1 PDU に収まらないので分割して運ぶ。
        //
        //   1. Phone -> PC  PAIR_KEY_READ  [0x08][offset]                 を繰り返し、
        //      PC -> Phone  PAIR_KEY_CHUNK [0x09][offset][total][data]    で PcKeyBundle を受け取る
        //   2. スマホは SHA-256(PcKeyBundle) を QR の値と照合する
        //   3. Phone -> PC  PAIR_UPLOAD    [0x0A][offset][total][data]    で
        //      PhoneKeyBundle || 端末名 (UTF-8) を送る。途中の断片には
        //      PC -> Phone  PAIR_UPLOAD_ACK [0x0B][次の offset] が、最後の断片には PAIR_RESPONSE が返る
        //
        // offset / total はビッグエンディアン 2 バイト。枠の組み立てと検査は PairingTransfer にある。
        // 端末名は PC 側の登録名の初期値にするだけのもので、この時点では未認証。
        // ------------------------------------------------------------------
        public const byte OpPairKeyRead = PairingTransfer.OpKeyRead;
        public const byte OpPairKeyChunk = PairingTransfer.OpKeyChunk;
        public const byte OpPairUpload = PairingTransfer.OpUpload;
        public const byte OpPairUploadAck = PairingTransfer.OpUploadAck;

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
        // Auth opcode (Phase 5c: 接続ごとのセッション確立)
        //
        //   1. Phone -> PC   HELLO     [0x03][deviceId 16B][nonceC 16B]
        //   2. PC -> Phone   CHALLENGE [0x04][nonceS 16B]                 (Notify)
        //   3. 双方          SessionKey = HKDF(PairingKey, nonceC||nonceS, "CRK-session-v1")
        //   4. Phone -> PC   CONFIRM   [0x05][HMAC("client"||nonceC||nonceS) 32B]
        //   5. PC -> Phone   ACCEPT    [0x06][HMAC("server"||nonceC||nonceS) 32B]  (Notify)
        //
        // 手順 4 が通るまで、PC は Control への書き込みを一切受け付けない。
        // 手順 5 でスマホ側も PC を検証するので相互認証になる。
        // ------------------------------------------------------------------

        public const byte OpHello = 0x03;
        public const byte OpChallenge = 0x04;
        public const byte OpConfirm = 0x05;
        public const byte OpAccept = 0x06;

        /// <summary>
        /// セッション確立の失敗 (PC -> Phone, Notify)。[0] opcode / [1] reason
        ///
        /// Goal.md では State の 0x14 で返す想定だったが、スマホは Auth の応答を
        /// 待っているので、待ち受けと同じ characteristic に載せる。State の通知は
        /// どの要求への応答なのか対応づけられない。
        /// </summary>
        public const byte OpAuthFail = 0x07;

        // AuthFail の reason
        public const byte AuthUnknownDevice = 0x01;   // 知らない deviceId
        public const byte AuthBadRequest = 0x02;      // 長さが合わない
        public const byte AuthNoSession = 0x03;       // HELLO より先に CONFIRM が来た
        public const byte AuthMacMismatch = 0x04;     // HMAC が一致しない
        public const byte AuthTooManyFailures = 0x05; // 失敗が続いたので一時的に締め出し中

        public const int NonceSize = 16;
        public const int MacSize = 32;
        public const int DeviceIdSize = 16;

        public const int HelloLength = 1 + DeviceIdSize + NonceSize;   // 33
        public const int ChallengeLength = 1 + NonceSize;              // 17
        public const int ConfirmLength = 1 + MacSize;                  // 33
        public const int AcceptLength = 1 + MacSize;                   // 33

        /// <summary>セッション確立の失敗を何回まで許すか。超えたら一定時間受け付けない。</summary>
        public const int MaxAuthFailures = 3;

        public static byte[] Challenge(byte[] nonceServer)
        {
            var payload = new byte[ChallengeLength];
            payload[0] = OpChallenge;
            Array.Copy(nonceServer, 0, payload, 1, NonceSize);
            return payload;
        }

        public static byte[] Accept(byte[] mac)
        {
            var payload = new byte[AcceptLength];
            payload[0] = OpAccept;
            Array.Copy(mac, 0, payload, 1, MacSize);
            return payload;
        }

        public static byte[] AuthFail(byte reason) => new byte[] { OpAuthFail, reason };

        // ------------------------------------------------------------------
        // Control opcode (Central -> Peripheral)
        // ------------------------------------------------------------------
        public const byte OpButton = 0x01;

        internal static bool IsValidControl(byte[] data)
        {
            if (data == null || data.Length != 4) return false;
            if (data[0] == OpRequestLayout) return true;
            if (data[1] >= Model.DefaultLayout.ProfileCount) return false;
            return data[0] switch
            {
                OpButton => data[3] <= 1,
                OpProfile => true,
                OpAnalog or OpAnalogDelta => data[2] < MaxSliders,
                _ => false
            };
        }
        public const byte OpProfile = 0x02;
        /// <summary>
        /// スライダーの絶対値 (Phone -> PC)。[0x03][profile][sliderId][value 0-255]
        ///
        /// **廃止。** 触れた位置の値へいきなり飛ぶので、音量で誤タッチすると危険だった。
        /// 今のスマホは送らず、PC は受け取っても無視する。番号は古い版との
        /// 互換のため欠番として残す (別の意味で使い回さないこと)。
        /// </summary>
        public const byte OpAnalog = 0x03;

        /// <summary>
        /// スライダーの相対値 (Phone -> PC)。[0x04][profile][sliderId][delta int8]
        /// delta はジェスチャー中の相対ノッチ差分 (10dp=1ノッチ)。
        /// </summary>
        public const byte OpAnalogDelta = 0x04;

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

        /// <summary>
        /// 生存通知 (PC -> スマホ)。[0x17] の 1 バイト。
        ///
        /// **PC アプリが生きていることを示せる唯一の手段。**
        /// Windows はアプリのプロセスが消えても GATT の登録を保持し、
        /// Info の読み取りに**正しい値で応答し続ける** (実測)。
        /// 読み取りでは生きた相手と死んだ登録を区別できない。
        ///
        /// これが効くのは State がセッション鍵で封をされているから。
        /// Windows は鍵を持たないので偽造できず、カウンタも進められない。
        /// </summary>
        public const byte OpAlive = 0x17;

        public static byte[] Alive() => new byte[] { OpAlive };

        /// <summary>
        /// スライダーの定義 (PC -> Phone)。
        ///   [0x16][profile][sliderId][mode][UTF-8 ラベル]
        /// mode は今は常に 1=相対。0=絶対 は廃止したが、古い版との互換のため
        /// バイトは残してある (PC は 1 だけを送り、スマホは値に関わらず相対として扱う)。
        /// 0x10〜0x12 の一括送信に混ぜて送る。
        /// </summary>
        public const byte OpSliderDef = 0x16;

        /// <summary>
        /// スライダーの現在値 (PC -> Phone)。[0x15][profile][sliderId][value]
        ///
        /// 音量スライダーの今の音量を知らせる。スマホは相対バーの背景に
        /// 表示するだけで、操作の基準にはしない (相対操作なので不要)。
        /// 他のアプリで音量が変わったときも追従する。
        /// </summary>
        public const byte OpSliderValue = 0x15;

        /// <summary>1プロファイルに置けるスライダーの本数の上限。</summary>
        public const int MaxSliders = 2;

        /// <summary>スライダーのラベルの最大バイト数。ボタンより短くてよい。</summary>
        public const int MaxSliderLabelBytes = 32;

        /// <summary>SliderDef のヘッダ (opcode + profile + sliderId + mode)。</summary>
        public const int SliderDefHeaderBytes = 4;

        /// <summary>廃止 (欠番)。<see cref="OpAnalog"/> を参照。</summary>
        public const byte SliderModeAbsolute = 0;
        public const byte SliderModeRelative = 1;

        /// <summary>
        /// プロトコルの版。**Info の中身を変えたら必ず上げること。**
        /// スマホは読んだ版がこれと違えば接続を中止する。黙って解釈すると
        /// PC 名がずれて化けるだけで、原因が分からなくなる。
        ///
        /// 5: ペアリングを P-256 ECDH + ML-KEM-768 のハイブリッドにした (耐量子化)。
        ///    QR は CRK2 になり、鍵は Auth で分割して運ぶ (0x08〜0x0B)。v1 の 0x01 は廃止。
        ///    セッション確立と Control/State の暗号化は変えていない。
        /// 4: 相対値 (0x04) の delta の意味を変えた。中央からの振れ量 (ジョグの速さ) から、
        ///    タッチ開始点からの移動ノッチ数の差分 (10dp = 1 ノッチ) になった。
        ///    同じバイト列でも解釈が違うので、v3 と混ぜてはいけない。
        /// 3: State に生存通知 (0x17) を足した。これが来ないとスマホは
        ///    12 秒で切るので、送らない PC に繋がせてはいけない。
        /// 2: Info からプロファイルごとのグリッドサイズを外した。
        ///    デバイスに依らない値だけを載せる形にしたため。
        /// 1: 最初の版。
        /// </summary>
        public const int ProtocolVersion = 5;

        /// <summary>
        /// ラベルの最大バイト数。ボタンの見出しとして読める長さの上限であって、
        /// 帯域の都合ではない。実際に載る長さは MTU 次第で更に縮む
        /// (<see cref="LabelBudget"/> 参照)。
        /// </summary>
        public const int MaxLabelBytes = 64;

        /// <summary>ATT の通知ヘッダ。Notify に載る本体は MTU からこれを引いた分。</summary>
        public const int NotifyHeaderBytes = 3;

        /// <summary>ButtonLabel のヘッダ (opcode + profile + buttonId)。</summary>
        public const int ButtonLabelHeaderBytes = 3;

        /// <summary>
        /// <see cref="MaxLabelBytes"/> のラベルを丸ごと載せるのに必要な MTU。
        ///
        /// 3 (ATT) + 24 (GCM のカウンタ8 + タグ16) + 3 (ラベルのヘッダ) + 64 = 94。
        /// 要求している MTU は 247、Pixel 7a の実測は 517 なので通常は余裕がある。
        /// これを下回る接続は実機で一度も見ていない。見かけたらフラグメント分割の
        /// 実装を検討する (Goal.md「Phase 6 の仕様」参照)。
        /// </summary>
        public const int PduForFullLabel =
            NotifyHeaderBytes + CrkCrypto.FrameOverhead + ButtonLabelHeaderBytes + MaxLabelBytes;

        /// <summary>
        /// 交渉済みの MTU から、ラベルに使えるバイト数を求める。
        /// 負になることもある (MTU 23 では GCM のオーバヘッドすら載らない)。
        /// </summary>
        public static int LabelBudget(int maxPduSize) =>
            Math.Min(MaxLabelBytes,
                     maxPduSize - NotifyHeaderBytes - CrkCrypto.FrameOverhead - ButtonLabelHeaderBytes);

        /// <summary>
        /// レイアウト送信の開始。スマホ側はこれを受けたら該当プロファイルの
        /// ラベルを一旦破棄する。空ラベルは送らないので、この破棄が無いと
        /// 消したはずのラベルが残ってしまう。
        ///   [0] opcode / [1] profile / [2] cols / [3] rows / [4] sliderCount
        /// </summary>
        public static byte[] LayoutBegin(int profile, int cols, int rows, int sliderCount) =>
            new byte[] { OpLayoutBegin, (byte)profile, (byte)cols, (byte)rows, (byte)sliderCount };

        /// <summary>
        /// 面の切り替え通知 (PC -> スマホ)。[0x13][profile]
        ///
        /// **スマホはこれを受けても 0x02 を送り返さない。** 送り返すとループになる。
        /// 送る側は <see cref="Model.DeviceConfig.ActiveProfile"/> も一緒に動かすこと。
        /// これがずれると 0x15 が違う面のスライダー宛に飛ぶ。
        /// </summary>
        public static byte[] ProfileChanged(int profile) =>
            new byte[] { OpProfileChanged, (byte)profile };

        /// <summary>レイアウト送信の終了。スマホ側はここで画面に反映する。</summary>
        public static byte[] LayoutEnd(int profile) =>
            new byte[] { OpLayoutEnd, (byte)profile };

        /// <summary>
        /// State の ButtonLabel フレームを組み立てる。
        ///   [0] opcode / [1] profile / [2] buttonId / [3..] UTF-8 のラベル
        /// </summary>
        public static byte[] ButtonLabel(int profile, int buttonId, string label) =>
            ButtonLabel(profile, buttonId, label, MaxLabelBytes, out _);

        /// <summary>
        /// 載る長さを指定してラベルフレームを組み立てる。
        /// 切り詰めたかどうかを返すので、呼び出し側はログに出せる
        /// (黙って短くなると「PC で設定したのにスマホの表示が違う」で悩むことになる)。
        /// </summary>
        public static byte[] ButtonLabel(int profile, int buttonId, string label,
                                         int maxLabelBytes, out bool truncated)
        {
            byte[] text = EncodeLabel(label, maxLabelBytes, out truncated);
            var payload = new byte[ButtonLabelHeaderBytes + text.Length];
            payload[0] = OpButtonLabel;
            payload[1] = (byte)profile;
            payload[2] = (byte)buttonId;
            Array.Copy(text, 0, payload, ButtonLabelHeaderBytes, text.Length);
            return payload;
        }

        /// <summary>
        /// スライダーの定義フレームを組み立てる。
        ///   [0] opcode / [1] profile / [2] sliderId / [3] mode / [4..] UTF-8 のラベル
        /// </summary>
        public static byte[] SliderDef(int profile, int sliderId, byte mode, string label,
                                       int maxLabelBytes, out bool truncated)
        {
            byte[] text = EncodeLabel(label, Math.Min(maxLabelBytes, MaxSliderLabelBytes), out truncated);
            var payload = new byte[SliderDefHeaderBytes + text.Length];
            payload[0] = OpSliderDef;
            payload[1] = (byte)profile;
            payload[2] = (byte)sliderId;
            payload[3] = mode;
            Array.Copy(text, 0, payload, SliderDefHeaderBytes, text.Length);
            return payload;
        }

        /// <summary>スライダーの現在値。[0x15][profile][sliderId][value]</summary>
        public static byte[] SliderValue(int profile, int sliderId, byte value) =>
            new byte[] { OpSliderValue, (byte)profile, (byte)sliderId, value };

        static byte[] EncodeLabel(string label, int maxBytes, out bool truncated)
        {
            truncated = false;
            if (string.IsNullOrEmpty(label)) return new byte[0];

            // MTU が極端に小さいと予算が 0 以下になる。ラベルは諦めるが、
            // フレーム自体は送る (スマホ側は通し番号を出す)。
            if (maxBytes <= 0)
            {
                truncated = true;
                return new byte[0];
            }

            var encoding = System.Text.Encoding.UTF8;
            if (encoding.GetByteCount(label) <= maxBytes)
                return encoding.GetBytes(label);

            truncated = true;

            // UTF-8 のマルチバイト文字の途中で切らないよう、文字単位で詰める
            int chars = label.Length;
            while (chars > 0 && encoding.GetByteCount(label.Substring(0, chars)) > maxBytes)
                chars--;
            return encoding.GetBytes(label.Substring(0, chars));
        }
    }
}
