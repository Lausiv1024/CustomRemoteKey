using Phone.Ble.Security;

namespace Phone.Ble;

/// <summary>
/// Goal.md で定義した BLE プロトコルの定数。
/// PC 側 (Peripheral) と揃える必要がある。
/// </summary>
internal static class CrkProtocol
{
    public static readonly Guid ServiceUuid = new("074a67bf-6c46-4d99-b802-6f5e15bceaba");
    public static readonly Guid AuthUuid = new("0985bbbe-c3de-4951-af0f-15fb45a83fc4");
    public static readonly Guid ControlUuid = new("abd9d14b-2cd2-40d6-b6b0-aab888f87564");
    public static readonly Guid StateUuid = new("efb7067d-ae62-4585-a95d-4df358b5510a");
    public static readonly Guid InfoUuid = new("49f804bc-a591-4948-b0c5-803fa120a807");

    /// <summary>要求する MTU。既定の 23 では State のラベル送信に足りない。</summary>
    public const int DesiredMtu = 247;

    /// <summary>
    /// スキャンを絞るのに使う UUID。**自前のサービス UUID ではない。**
    ///
    /// Windows の `GattServiceProvider` はカスタムサービスの 128bit UUID を
    /// 広告に載せない (6g で「広告のどこにも入っていない」ことを直接確認した)。
    /// 代わりに **Device Information Service (0x180A) を Complete 16bit list として
    /// 載せている**。フィルタに使えるのはこれだけ。
    ///
    /// 一般的な UUID なので他人の機器も引っかかりうる。**当たりかどうかは
    /// 必ず接続してサービスの有無で確かめること。** 実測では周囲 14 台のうち
    /// これを出していたのは PC 1 台だけだった。
    /// </summary>
    public static readonly Guid ScanFilterUuid = new("0000180a-0000-1000-8000-00805f9b34fb");

    /// <summary>
    /// PC の広告の見た目 (6g の実測)。`[Flags:0x18][UuidsComplete16Bit:180A]` の 2 つだけで、
    /// ローカル名は載っていない (`IsDiscoverable=false` のため)。
    /// これに合う相手を先に試す。合わなくても候補からは外さない
    /// (Windows の版が変われば形も変わりうるので、絞り込みには使うが除外はしない)。
    /// </summary>
    public const byte ExpectedAdvertisementFlags = 0x18;

    /// <summary>
    /// 期待するプロトコルの版。**PC 側と同じ値でなければならない。**
    /// 食い違ったまま読むと PC 名がずれて化けるだけなので、接続を中止する。
    /// 版ごとの変更点は PC 側の CrkProtocol.ProtocolVersion に書いてある。
    /// </summary>
    public const int ProtocolVersion = 5;

    // Auth opcode (Central <-> Peripheral)
    //
    // ペアリング (v5、ECDH + ML-KEM-768) は鍵が 1 PDU に収まらないので分割して運ぶ。
    // 手順と枠は PC 側の CrkProtocol と PairingTransfer に書いてある。
    // v4 までの 0x01 (ECDH の公開鍵だけを 1 回で送る要求) は廃止した。

    /// <summary>
    /// ペアリング応答 (PC -> Phone, Notify)。[0] opcode / [1] status / [2..17] デバイスID
    /// スマホの鍵の束の最後の断片への応答。途中の手順で失敗したときもこれが返る。
    /// </summary>
    public const byte OpPairResponse = 0x02;

    public const byte PairOk = 0x00;
    public const byte PairNotPairing = 0x01;
    public const byte PairBadRequest = 0x02;
    public const byte PairUnsupported = 0x03;

    public const byte OpPairKeyRead = PairingTransfer.OpKeyRead;
    public const byte OpPairKeyChunk = PairingTransfer.OpKeyChunk;
    public const byte OpPairUpload = PairingTransfer.OpUpload;
    public const byte OpPairUploadAck = PairingTransfer.OpUploadAck;

    /// <summary>端末名の最大バイト数。PC は 64 バイトまで受け付ける。</summary>
    public const int MaxDeviceNameBytes = 48;

    /// <summary>PC へ送る束: スマホの鍵の束 || 端末名 (UTF-8, 任意)。</summary>
    public static byte[] PairUploadPayload(byte[] phoneKeyBundle, string deviceName)
    {
        byte[] name = EncodeUtf8(deviceName, MaxDeviceNameBytes);
        var payload = new byte[phoneKeyBundle.Length + name.Length];
        phoneKeyBundle.CopyTo(payload, 0);
        name.CopyTo(payload, phoneKeyBundle.Length);
        return payload;
    }

    static byte[] EncodeUtf8(string text, int maxBytes)
    {
        if (string.IsNullOrEmpty(text)) return [];

        var encoding = System.Text.Encoding.UTF8;
        if (encoding.GetByteCount(text) <= maxBytes) return encoding.GetBytes(text);

        // マルチバイト文字の途中で切らない
        int chars = text.Length;
        while (chars > 0 && encoding.GetByteCount(text[..chars]) > maxBytes) chars--;
        return encoding.GetBytes(text[..chars]);
    }

    // ------------------------------------------------------------------
    // Auth opcode (Phase 5c: 接続ごとのセッション確立)
    //
    //   1. Phone -> PC   HELLO     [0x03][deviceId 16B][nonceC 16B]
    //   2. PC -> Phone   CHALLENGE [0x04][nonceS 16B]                 (Notify)
    //   3. 双方          SessionKey = HKDF(PairingKey, nonceC||nonceS, "CRK-session-v1")
    //   4. Phone -> PC   CONFIRM   [0x05][HMAC("client"||nonceC||nonceS) 32B]
    //   5. PC -> Phone   ACCEPT    [0x06][HMAC("server"||nonceC||nonceS) 32B]  (Notify)
    // ------------------------------------------------------------------

    public const byte OpHello = 0x03;
    public const byte OpChallenge = 0x04;
    public const byte OpConfirm = 0x05;
    public const byte OpAccept = 0x06;

    /// <summary>セッション確立の失敗 (PC -> Phone, Notify)。[0] opcode / [1] reason</summary>
    public const byte OpAuthFail = 0x07;

    public const byte AuthUnknownDevice = 0x01;
    public const byte AuthBadRequest = 0x02;
    public const byte AuthNoSession = 0x03;
    public const byte AuthMacMismatch = 0x04;
    public const byte AuthTooManyFailures = 0x05;

    public const int NonceSize = 16;
    public const int MacSize = 32;
    public const int DeviceIdSize = 16;

    public const int ChallengeLength = 1 + NonceSize;
    public const int AcceptLength = 1 + MacSize;

    public static byte[] Hello(Guid deviceId, byte[] nonceClient)
    {
        var payload = new byte[1 + DeviceIdSize + NonceSize];
        payload[0] = OpHello;
        deviceId.ToByteArray().CopyTo(payload, 1);
        nonceClient.CopyTo(payload, 1 + DeviceIdSize);
        return payload;
    }

    public static byte[] Confirm(byte[] mac)
    {
        var payload = new byte[1 + MacSize];
        payload[0] = OpConfirm;
        mac.CopyTo(payload, 1);
        return payload;
    }

    /// <summary>AuthFail の reason をそのままユーザーに見せる文言にする。</summary>
    public static string DescribeAuthFail(byte reason) => reason switch
    {
        AuthUnknownDevice =>
            "PC がこの端末を知らないと言っています。PC 側でデバイスが削除された可能性があります。ペアリングし直してください。",
        AuthBadRequest => "PC がセッション要求を受け付けませんでした。",
        AuthNoSession => "PC 側のセッションが失われました。接続し直してください。",
        AuthMacMismatch =>
            "PC との照合に失敗しました。ペアリング情報が食い違っています。ペアリングし直してください。",
        AuthTooManyFailures => "失敗が続いたため PC が一時的に受け付けを止めています。少し待ってからやり直してください。",
        _ => $"PC がセッションを拒否しました (reason=0x{reason:X2})。",
    };

    // Control opcode (Central -> Peripheral)
    public const byte OpButton = 0x01;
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
    /// delta はジェスチャー中の相対ノッチ差分 (10dp = 1ノッチ)。
    ///
    /// **取りこぼすとズレがそのまま残る** (自己修復しない)。
    /// 1 回の delta を大きくしすぎないこと。
    /// </summary>
    public const byte OpAnalogDelta = 0x04;

    /// <summary>レイアウトの再送要求。接続直後に送る。</summary>
    public const byte OpRequestLayout = 0x05;

    // State opcode (Peripheral -> Central)
    public const byte OpLayoutBegin = 0x10;
    public const byte OpButtonLabel = 0x11;
    public const byte OpLayoutEnd = 0x12;
    public const byte OpProfileChanged = 0x13;
    public const byte OpError = 0x14;

    /// <summary>
    /// 生存通知 (PC -> スマホ)。[0x17] の 1 バイト。3 秒ごとに届く。
    ///
    /// **PC アプリが生きていることを確かめる唯一の手段。**
    /// Windows はアプリのプロセスが消えても GATT の登録を保持し、
    /// Info の読み取りに**正しい値で応答し続ける** (実測)。
    /// 読み取りでは生きた相手と死んだ登録を区別できない。
    ///
    /// これが効くのは State がセッション鍵で封をされているから。
    /// Windows は鍵を持たないので偽造できず、カウンタも進められない。
    /// </summary>
    public const byte OpAlive = 0x17;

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

    /// <summary>Control は 4 バイト固定長。opcode, profile, buttonId, state。</summary>
    public static byte[] ButtonEvent(int profile, int buttonId, bool pressed) =>
        [OpButton, (byte)profile, (byte)buttonId, pressed ? (byte)1 : (byte)0];

    public static byte[] RequestLayout() => [OpRequestLayout, 0, 0, 0];

    /// <summary>
    /// スライダーの相対値。[0x04][profile][sliderId][delta int8]
    /// delta は 2 の補数でそのまま 1 バイトに載せる。
    /// </summary>
    public static byte[] SliderDelta(int profile, int sliderId, sbyte delta) =>
        [OpAnalogDelta, (byte)profile, (byte)sliderId, unchecked((byte)delta)];

    public static byte[] ProfileChange(int profile) =>
        [OpProfile, (byte)profile, 0, 0];
}
