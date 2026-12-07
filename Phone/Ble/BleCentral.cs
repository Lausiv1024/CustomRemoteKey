using Phone.Ble.Security;
using Plugin.BLE;
using Plugin.BLE.Abstractions;
using Plugin.BLE.Abstractions.Contracts;
using Plugin.BLE.Abstractions.EventArgs;
using System.Security.Cryptography;

namespace Phone.Ble;

/// <summary>ペアリングの結果。失敗理由はそのままユーザーに見せる。</summary>
internal sealed class PairingOutcome
{
    public bool Success { get; init; }
    public string Error { get; init; }
    public Guid DeviceId { get; init; }
    public byte[] PairingKey { get; init; }
    public string ConfirmCode { get; init; }

    public static PairingOutcome Fail(string error) => new() { Success = false, Error = error };
}

/// <summary>
/// Phase 2b の疎通用 Central 実装。
///
/// PC (Peripheral) の GATT サーバに接続し、Control へボタンイベントを書き、
/// State の通知を受け取る。Auth ではペアリング (5b) とセッション確立 (5c) を扱う。
/// Control/State の暗号化 (5d) はまだ。
/// </summary>
internal sealed class BleCentral
{
    readonly IBluetoothLE _ble = CrossBluetoothLE.Current;
    readonly IAdapter _adapter;

    IDevice _device;
    ICharacteristic _control;
    ICharacteristic _state;

    /// <summary>
    /// 押しっぱなしの間、press を定期的に再送する間隔。
    /// これが無いと PC 側は「長押し中」と「release の取りこぼし」を区別できず、
    /// ウォッチドッグが正当な長押しを打ち切ってしまう。
    /// </summary>
    static readonly TimeSpan KeepaliveInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// 生存確認を見に行く間隔。**電波は出さない。**
    /// 最後に State が届いてからの時間を測るだけ。
    ///
    /// PC 側のプロセスが落ちても、Windows は OS レベルの LE リンクを維持することがあり、
    /// Plugin.BLE の切断イベントが発火しない。さらに Control は WriteWithoutResponse
    /// (ACK 無し) なので送信失敗も表に出ず、繋がっているつもりのまま何も効かない
    /// 状態になる。
    ///
    /// 以前はここで Info を読んで確かめていたが、**Windows がアプリの死後も
    /// 正しい値で応答し続ける**ので意味が無かった (実測)。
    /// 今は PC から届く生存通知 (0x17) の途絶で判定する。
    /// </summary>
    static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(5);

    /// <summary>
    /// State が何も届かなくなってから、死んだとみなすまで。
    ///
    /// PC は 3 秒ごとに生存通知 (0x17) を送るので、**4 回ぶん**の余裕がある。
    /// 短くしすぎないこと。グリッドの組み直しで UI スレッドが塞がる間も
    /// 受信は続くが、余裕は残しておく。
    /// </summary>
    static readonly TimeSpan StateSilenceLimit = TimeSpan.FromSeconds(12);

    readonly HashSet<(int Profile, int ButtonId)> _held = new();
    readonly SemaphoreSlim _writeLock = new(1, 1);
    System.Threading.Timer _keepalive;
    System.Threading.Timer _heartbeat;

    /// <summary>
    /// 最後に**復号できた** State を受け取った時刻 (UTC)。
    /// 復号できたということは、PC アプリが生きていてセッション鍵を持っている
    /// ということ。Windows には偽造できない。
    /// </summary>
    DateTime _lastStateAt;
    /// <summary>
    /// Info の characteristic。接続時に 1 回読むだけで、定期的には読まない
    /// (読んでも PC アプリの生死は分からないため)。
    /// </summary>
    ICharacteristic _info;
    ICharacteristic _auth;

    /// <summary>この接続で使うペアリング情報。ConnectAsync が受け取る。</summary>
    PairedPc _paired;

    /// <summary>
    /// 今つないでいる PC の BLE アドレス。未接続なら null。
    /// 設定画面から「今つないでいる相手かどうか」を見るのに使う。
    /// </summary>
    public string ConnectedAddress { get; private set; }

    /// <summary>
    /// Auth の応答を 1 通だけ待つための受け皿。
    /// 期待していない opcode の通知で起こされないよう、待っている種類も持つ。
    /// </summary>
    sealed class AuthWaiter
    {
        public byte Expected { get; init; }

        /// <summary>
        /// ペアリングの途中の手順では、PC は失敗を PAIR_RESPONSE で返す。
        /// そのときは期待した opcode でなくてもこれを拾う。
        /// </summary>
        public bool AcceptsPairResponse { get; init; }

        public TaskCompletionSource<byte[]> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Accepts(byte opcode) =>
            opcode == Expected || opcode == CrkProtocol.OpAuthFail ||
            (AcceptsPairResponse && opcode == CrkProtocol.OpPairResponse);
    }

    AuthWaiter _authWaiter;

    /// <summary>
    /// 交渉できた MTU。ペアリングの鍵を分割する大きさを決める。
    /// 交渉に失敗したときは既定の 23 のまま (遅くなるだけで通る)。
    /// </summary>
    int _mtu = 23;

    /// <summary>
    /// 接続ごとのセッション鍵 (Phase 5c)。確立できていなければ null。
    /// Phase 5d ではこれで Control / State に AES-GCM を掛ける。
    /// </summary>
    byte[] _sessionKey;

    /// <summary>
    /// 次に Control を送るときのカウンタ。**同じセッション鍵で同じ値を二度使うと
    /// GCM が破れる**ので、増やすところと暗号化するところは必ず
    /// <see cref="_writeLock"/> の中で行う。
    /// </summary>
    ulong _sendCounter;

    /// <summary>最後に受け入れた State のカウンタ。これ以下は破棄する。</summary>
    ulong _lastReceivedCounter;

    /// <summary>受信カウンタを触るときのロック。通知は BLE のスレッドから来る。</summary>
    readonly object _receiveGate = new();

    /// <summary>
    /// PC がこの接続を認証したか。false の間、PC は Control を黙って捨てる。
    /// </summary>
    public bool IsAuthenticated => _sessionKey is not null;

    public event Action<string> Log;
    public event Action ConnectionStateChanged;
    public event Action<byte[]> StateReceived;

    /// <summary>
    /// 接続が失われた (Phase 6g)。**自分で切ったときにも上がる**ので、
    /// 繋ぎ直すかどうかは受け取った側が決めること。
    ///
    /// 候補を確かめるために繋いだ相手を離すときにも上がる。
    /// 「繋がっていないこと」だけを根拠に繋ぎ直すと、探索中に自分で
    /// 自分を蹴り続ける輪になる。
    /// </summary>
    public event Action Disconnected;

    public bool IsConnected => _device is { State: DeviceState.Connected } && _control is not null;

    /// <summary>
    /// 直前の接続試行が「プロトコルの版違い」で終わったか。
    /// GATT キャッシュを捨てての張り直しは無意味なので、それを止めるために持つ。
    /// </summary>
    bool _protocolMismatch;

    /// <summary>接続時に Info から読んだ PC 名。ペアリングの登録名に使う。</summary>
    public string PcName { get; private set; }

    public BleCentral()
    {
        _adapter = _ble.Adapter;
        _adapter.DeviceConnectionLost += (_, e) =>
        {
            Report($"接続が切れました: {e.Device?.Name}");
            Cleanup();
            Disconnected?.Invoke();
        };
        _adapter.DeviceDisconnected += (_, e) =>
        {
            Report($"切断されました: {e.Device?.Name}");
            Cleanup();
            Disconnected?.Invoke();
        };
    }

    void Report(string message)
    {
        System.Diagnostics.Debug.WriteLine($"[BLE] {message}");
        Log?.Invoke(message);
    }

    /// <summary>
    /// PC に接続する。
    /// </summary>
    /// <param name="pc">
    /// ペアリング済みの PC。渡すと接続後にセッションを確立する。null のときは
    /// 未認証のまま繋ぐ (ペアリングの最中はこちら)。PC は未認証の接続からの
    /// Control を黙って捨てるので、この場合ボタンは効かない。
    /// </param>
    /// <param name="bleAddress">
    /// 16進12桁の BLE アドレス。ペアリング QR から得たものを渡すとスキャンを飛ばして直結する。
    /// Windows はアドバタイズにカスタムサービスの UUID を載せないため、スキャン経路は
    /// 「片っ端から繋いでサービスを確認する」しかなく遅い。分かっているなら直結が確実。
    /// 省略すると <paramref name="pc"/> のアドレスを使う。
    /// </param>
    /// <param name="allowSlowScan">
    /// 絞り込みで見つからなかったとき、フィルタなしの全部スキャンまで落ちてよいか
    /// (Phase 6g)。**自動再接続からは false にすること。**
    /// あちらは 10 秒のスキャンに加えて候補 8 台へ 10 秒ずつ繋ぎに行くので、
    /// PC が消えている間ずっと繰り返すと電池を食い、近くの他人の機器を
    /// 叩き続けることになる。手で「接続」を押したときだけ使う保険。
    /// </param>
    public async Task<bool> ConnectAsync(
        PairedPc pc, string bleAddress = null, CancellationToken ct = default,
        bool allowSlowScan = true)
    {
        bleAddress ??= pc?.BleAddress;

        if (IsConnected)
        {
            if (pc is null || (IsAuthenticated && ConnectedAddress == bleAddress)) return true;
            // GATT 接続だけが残った場合も認証を飛ばさず、接続からやり直す。
            await DisconnectAsync();
        }

        if (!_ble.IsAvailable)
        {
            Report("この端末は BLE に対応していません。");
            return false;
        }
        if (!_ble.IsOn)
        {
            Report("Bluetooth がオフです。オンにしてください。");
            return false;
        }

        // Phase 6g: 経路の順番は「相手がどれだけ分かっているか」で変える。
        //
        //   ペアリング中 (pc == null): QR のアドレスが利用者の意思そのもの。
        //     まず直結して、その PC に確実に繋ぐ。
        //   再接続 (pc != null): 直結は**外れることの方が多い** (PC は RPA を
        //     広告するので QR の公開アドレスでは繋がらない)。3 秒を捨てるだけなので、
        //     0.5 秒で見つかる絞り込みスキャンを先に回す。
        //
        // 一番遅いフィルタなしスキャンは、どちらの経路でも最後の保険。
        var device = pc is null
            ? await TryGetKnownDeviceAsync(bleAddress, ct) ?? await ScanFilteredAsync(ct)
            : await ScanFilteredAsync(ct) ?? await TryGetKnownDeviceAsync(bleAddress, ct);

        if (device is null && allowSlowScan)
        {
            Report("絞り込みで見つからず。フィルタなしで再スキャンします。");
            device = await ScanUnfilteredAsync(ct);
        }
        if (device is null)
        {
            if (!allowSlowScan) Report("見つかりませんでした。");
            return false;
        }

        // PC 側アプリが再起動すると GATT のハンドルが変わる。Android は古いハンドルを
        // キャッシュしており、そのまま繋ぐと読み書きが黙って捨てられる (時々出る
        // 「サービスなし」も同じ原因)。1度目で駄目ならキャッシュを捨てて張り直す。
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            // 前回の切断で接続先情報が消えるため、試行ごとに設定する。
            _paired = pc;
            ConnectedAddress = bleAddress;
            _protocolMismatch = false;
            if (await TryEstablishAsync(device, ct)) return true;

            // 版が違うのは張り直しても直らない。キャッシュの話ではないので、
            // 見当違いの案内を重ねずにここで終わる。
            if (_protocolMismatch)
            {
                try { await _adapter.DisconnectDeviceAsync(device); } catch { }
                Cleanup();
                return false;
            }

            if (attempt == 1)
            {
                // **文面を OS で変える** (Phase 11 の下ごしらえ)。
                // GATT キャッシュを捨てられるのは Android だけなので、
                // それ以外で同じ文を出すと、していないことを報告することになる。
                Report(GattCacheCanBeDropped
                    ? "接続を確立できませんでした。GATT キャッシュを捨ててやり直します。"
                    : "接続を確立できませんでした。繋ぎ直します。");
                RefreshGattCache(device);
                try { await _adapter.DisconnectDeviceAsync(device); } catch { }
                await Task.Delay(1500, ct);
            }
        }

        // PC 側アプリが強制終了された直後は、Windows が古い GATT 登録を
        // 1分ほど保持する。その間はサービスが見えるのに応答が返らない。
        // こちらから消す手段が無いので、待つよう促すしかない。
        Report("PC 側アプリを強制終了した直後は、Windows が古い接続情報を"
             + "1分ほど保持します。少し待ってからもう一度お試しください。");
        try { await _adapter.DisconnectDeviceAsync(device); } catch { }
        Cleanup();
        return false;
    }

    /// <summary>
    /// Plugin.BLE の「相手が LE 対応か」の事前チェック。**必ず false にする。**
    ///
    /// Android は一度もスキャンしていないアドレスの BluetoothDeviceType を Unknown と
    /// 答える。チェックを有効にすると Plugin.BLE はそこで接続を拒否するので、
    /// **QR を読んだ直後の初回ペアリングが必ず失敗する** (アドレスは QR から
    /// 分かっているのにスキャンしないと繋げない、という矛盾になる)。
    ///
    /// 実機で判明: Pixel 7a では Phase 2b のスキャンで型が学習済みだったため
    /// 表面化せず、まっさらな Galaxy Tab S9 FE で初めて出た。
    ///   「Device 00000000-0000-0000-0000-cc4740fd0c35 does not support BLE,
    ///     type is Unknown.」
    ///
    /// 相手が BLE ペリフェラルであることは QR の時点で分かっているので、
    /// このチェックに用は無い。繋がらなければ例外で分かる。
    /// </summary>
    const bool CheckIsLeDeviceType = false;

    /// <summary>
    /// BLE アドレスから直接繋ぐ。失敗しても null を返すだけで、呼び出し側はスキャンに落ちる。
    /// </summary>
    async Task<IDevice> TryGetKnownDeviceAsync(string bleAddress, CancellationToken ct)
    {
        var deviceId = PairingQr.ToDeviceId(bleAddress);
        if (deviceId is null) return null;

        try
        {
            Report($"アドレス直結を試します: {PairingQr.ToDisplay(bleAddress)}");

            // Phase 6g: 15 秒 -> 3 秒。**この経路は当たらないことの方が多い**
            // (PC は RPA を広告するので、QR に載っている公開アドレスでは繋がらない)。
            // 当たるのは Android がそのアドレスを学習済みのときだけで、
            // そのときは 200〜600ms で返る。待つ意味があるのはそこまで。
            // 外れたときは 0x180A のスキャンが 1 秒以内に見つける。
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));

            var device = await _adapter.ConnectToKnownDeviceAsync(
                deviceId.Value,
                new ConnectParameters(false, true, ConnectionParameterSet.Balanced, CheckIsLeDeviceType),
                timeout.Token);

            Report("アドレス直結に成功しました。");
            return device;
        }
        catch (Exception ex)
        {
            Report($"アドレス直結に失敗: {ex.Message}。スキャンに切り替えます。");
            return null;
        }
    }

    async Task<bool> TryEstablishAsync(IDevice device, CancellationToken ct)
    {
        try
        {
            Report($"接続中: {device.Name ?? "(名前なし)"} / {device.Id}");
            // 探索時に接続済みの場合がある (サービス確認のため接続するので)
            if (device.State != DeviceState.Connected)
            {
                // forceBleTransport: BR/EDR ではなく BLE で繋ぐことを明示する
                await _adapter.ConnectToDeviceAsync(
                    device,
                    new ConnectParameters(false, true, ConnectionParameterSet.Balanced, CheckIsLeDeviceType),
                    ct);
            }
            _device = device;

            // 既定 MTU 23 では State のラベルが載らないので広げる
            var mtu = await _device.RequestMtuAsync(CrkProtocol.DesiredMtu, ct);
            _mtu = mtu >= 23 ? mtu : 23;
            Report($"MTU: {mtu}");

            // ボタン入力のレイテンシは connection interval に律速される
            _device.UpdateConnectionInterval(ConnectionInterval.High);

            var service = await _device.GetServiceAsync(CrkProtocol.ServiceUuid, ct);
            if (service is null)
            {
                Report("サービスが見つかりません。");
                await DisconnectAsync();
                return false;
            }

            _control = await service.GetCharacteristicAsync(CrkProtocol.ControlUuid);
            _state = await service.GetCharacteristicAsync(CrkProtocol.StateUuid);
            if (_control is null || _state is null)
            {
                Report("Control / State の characteristic が見つかりません。");
                await DisconnectAsync();
                return false;
            }

            // ACK を待たない。取りこぼしよりレイテンシを優先する。
            _control.WriteType = CharacteristicWriteType.WithoutResponse;
            ConnectionStateChanged?.Invoke();

            _state.ValueUpdated += OnStateUpdated;
            await _state.StartUpdatesAsync(ct);

            // Auth はペアリング (Phase 5b) とセッション確立 (Phase 5c) で使う。
            // 無くても操作自体はできるので、見つからなくても接続は続ける。
            _auth = await service.GetCharacteristicAsync(CrkProtocol.AuthUuid);
            if (_auth is not null)
            {
                _auth.ValueUpdated += OnAuthUpdated;
                await _auth.StartUpdatesAsync(ct);
            }
            else
            {
                Report("Auth の characteristic が見つかりません (ペアリングはできません)。");
            }

            // 実際に応答が返るか確かめる。GATT キャッシュが古いと、接続もサービス取得も
            // 成功しているように見えて読み書きだけが通らない。ここで弾く。
            var info = await ReadInfoAsync(service, ct);
            if (info != InfoResult.Ok)
            {
                // 版の食い違いは ReadInfoAsync が既に何が悪いか言っている。
                // ここで「キャッシュが古い」と重ねると読み手が混乱する。
                if (info == InfoResult.Unreadable)
                    Report("PC から応答がありません (GATT キャッシュが古い可能性)。");
                Cleanup();
                return false;
            }

            // Phase 5c: ここから先の Control は認証済みでないと PC に捨てられる。
            // QR 登録中だけ未認証接続を許す。登録済みPCの認証失敗は再接続の対象。
            if (_paired is null)
                Report("ペアリング情報がありません。PC の「デバイスの追加」から登録してください。");
            else if (!await EstablishSessionAsync(_paired, ct))
            {
                Report("認証できませんでした。接続をやり直します。");
                await DisconnectAsync();
                return false;
            }

            _keepalive = new System.Threading.Timer(
                OnKeepaliveTick, null, KeepaliveInterval, KeepaliveInterval);
            // 繋いだ直後は「今まで生きていた」ことにする。最初の生存通知が
            // 来る前に時間切れで切ってしまわないため。
            _lastStateAt = DateTime.UtcNow;
            _heartbeat = new System.Threading.Timer(
                OnHeartbeatTick, null, HeartbeatInterval, HeartbeatInterval);

            // レイアウトを要求する。PC 側の購読検知は取りこぼすことがあるので、
            // こちらから毎回明示的に要求する。
            await WriteControlAsync(CrkProtocol.RequestLayout());

            Report("接続完了。");
            return true;
        }
        catch (OperationCanceledException)
        {
            Report("接続を中止しました。");
            return false;
        }
        catch (Exception ex)
        {
            Report($"接続に失敗: {ex.Message}");
            Cleanup();
            return false;
        }
    }

    /// <summary>絞り込みスキャンを打ち切るまで。見つかるのは実測 0.5 秒前後。</summary>
    const int FilteredScanTimeoutMs = 4000;

    /// <summary>
    /// 0x180A で絞ってスキャンする。**PC の見た目に合う相手が出たら即打ち切る。**
    /// 一般的な UUID なので、当たりかどうかは接続してサービスの有無で確かめる。
    /// </summary>
    async Task<IDevice> ScanFilteredAsync(CancellationToken ct)
    {
        var seen = new Dictionary<Guid, IDevice>();
        var looksRight = new TaskCompletionSource<bool>();

        void OnDiscovered(object sender, DeviceEventArgs e)
        {
            var d = e.Device;
            if (!seen.TryAdd(d.Id, d)) return;

            bool match = LooksLikeServer(d);
            var seenRecords = d.AdvertisementRecords is null ? "-"
                : string.Join(" ", d.AdvertisementRecords.Select(r =>
                    $"{r.Type}={(r.Data is null ? "null" : Convert.ToHexString(r.Data))}"));
            Report($"  候補: {d.Name ?? "(名前なし)"} RSSI={d.Rssi}{(match ? " (見た目が一致)" : "")} [{seenRecords}]");
            if (match) looksRight.TrySetResult(true);
        }

        _adapter.DeviceDiscovered += OnDiscovered;
        _adapter.ScanMode = ScanMode.LowLatency;
        _adapter.ScanTimeout = FilteredScanTimeoutMs;

        try
        {
            Report("スキャン中 (0x180A で絞り込み)...");
            var scan = _adapter.StartScanningForDevicesAsync(
                new ScanFilterOptions { ServiceUuids = [CrkProtocol.ScanFilterUuid] },
                deviceFilter: null,
                allowDuplicatesKey: false,
                cancellationToken: ct);

            await Task.WhenAny(looksRight.Task, scan);
            await _adapter.StopScanningForDevicesAsync();
        }
        finally
        {
            _adapter.DeviceDiscovered -= OnDiscovered;
        }

        if (seen.Count == 0) return null;

        // 見た目が合うものを先に、あとは電波の強い順。
        var order = seen.Values
            .OrderByDescending(LooksLikeServer)
            .ThenByDescending(d => d.Rssi)
            .ToList();

        Report($"{order.Count} 台が該当。順に確かめます。");
        return await ProbeCandidatesAsync(order, ct);
    }

    /// <summary>
    /// 広告の見た目が PC のものか。**これで候補を捨てはしない。**
    /// 並べる順と、スキャンを打ち切ってよいかの判断に使うだけ。
    ///
    /// 6g の実測で分かった広告の中身:
    /// ```
    /// Flags=18  UuidsComplete16Bit=180A  UuidsComplete128Bit=074A67BF...15BCEABA
    /// ```
    /// **128bit の方はこちらのサービス UUID そのもの。** ただし
    /// これはスキャン応答に載っているらしく、`ScanFilter` に
    /// この UUID を指定しても引っかからない (Android の
    /// オフロードフィルタが 128bit を扱いきれていない)。
    /// 拾えたあとで見る分には確実な印なので、ここで使う。
    /// </summary>
    /// <summary>
    /// この OS がスキャン結果に生の広告バイト (AD type) を載せてくるか
    /// (Phase 11 の下ごしらえ)。
    ///
    /// <para>Android は載せる。iOS は載せない。CoreBluetooth が返すのは
    /// <c>CBAdvertisementData</c> の決まった鍵だけで、<b>Flags は無い</b>。
    /// Plugin.BLE はそこから <c>AdvertisementRecords</c> を組み直しているので、
    /// iOS では Flags のレコードが出てこない。</para>
    ///
    /// <para><b>実機で確かめていない。</b>iPhone が無いため
    /// (Goal.md「iOS のための下ごしらえ」)。CoreBluetooth の仕様から
    /// 「出ないものを必須にしてはいけない」と判断しただけで、
    /// iOS で繋がることを確かめたわけではない。</para>
    /// </summary>
    const bool RawAdvertisementFlagsAvailable =
#if ANDROID
        true;
#else
        false;
#endif

    static bool LooksLikeServer(IDevice device)
    {
        // こちらのサービス UUID が載っていれば、それ以上確かな印は無い。
        if (AdvertisesOurService(device)) return true;

        var records = device.AdvertisementRecords;
        if (records is null || records.Count == 0) return false;

        bool flags = false, deviceInfo = false;
        foreach (var r in records)
        {
            if (r.Data is null) continue;
            switch (r.Type)
            {
                case AdvertisementRecordType.Flags:
                    if (r.Data.Length == 1 && r.Data[0] == CrkProtocol.ExpectedAdvertisementFlags)
                        flags = true;
                    break;

                case AdvertisementRecordType.UuidsComplete16Bit:
                    // 0x180A (Device Information Service)。
                    // **並びは両方見る。** BLE の線上はリトルエンディアン (0A 18) だが、
                    // Plugin.BLE が渡してくるのは 18 0A の並びだった (実測)。
                    if (r.Data.Length == 2
                        && ((r.Data[0] == 0x18 && r.Data[1] == 0x0A)
                            || (r.Data[0] == 0x0A && r.Data[1] == 0x18)))
                        deviceInfo = true;
                    break;
            }
        }

        // 128bit が拾えていないとき用の弱い判定。スキャン応答が
        // まだ届いていない段階ではこちらで拾う。
        //
        // **Flags を必須にできるのは Android だけ** (Phase 11 の下ごしらえ)。
        // iOS の CoreBluetooth は生の広告バイトを渡さず、
        // CBAdvertisementData の鍵から組み直したものしか出さない。
        // **Flags (AD type 0x01) はそこに含まれない**ので、
        // flags は iOS では永久に false になる。
        // そのまま `flags && deviceInfo` にすると、iOS ではこの弱い判定が
        // 絶対に成立しない = 128bit を拾えなかったときに手がかりが 0 になる。
        //
        // 判定を緩めるのは Flags を出せない側だけにする。**Android の判定は変えない**
        // (緩めると候補が増え、ProbeCandidates が余計な相手に繋ぎに行く)。
        return RawAdvertisementFlagsAvailable ? flags && deviceInfo : deviceInfo;
    }

    /// <summary>
    /// フィルタなしでスキャンし、広告内容をログに出しつつ候補を探す。
    /// 診断も兼ねる。
    /// </summary>
    async Task<IDevice> ScanUnfilteredAsync(CancellationToken ct)
    {
        var candidates = new Dictionary<Guid, IDevice>();

        void OnDiscovered(object sender, DeviceEventArgs e)
        {
            var d = e.Device;
            if (!candidates.TryAdd(d.Id, d)) return;

            var types = d.AdvertisementRecords is null
                ? "(記録なし)"
                : string.Join(",", d.AdvertisementRecords.Select(r => r.Type.ToString()));
            Report($"  {d.Name ?? "(名前なし)"} RSSI={d.Rssi} [{types}]");

            // 128bit UUID を広告している端末は生バイトも出す (照合が合わない原因の切り分け用)
            if (d.AdvertisementRecords is not null)
            {
                foreach (var r in d.AdvertisementRecords)
                {
                    if (r.Type is AdvertisementRecordType.UuidsComplete128Bit
                                or AdvertisementRecordType.UuidsIncomplete128Bit && r.Data is not null)
                        Report($"      {r.Type}: {Convert.ToHexString(r.Data)}");
                }
            }
        }

        _adapter.DeviceDiscovered += OnDiscovered;
        _adapter.ScanTimeout = 10000;
        try
        {
            await _adapter.StartScanningForDevicesAsync(
                scanFilterOptions: null, deviceFilter: null, allowDuplicatesKey: false, cancellationToken: ct);
            await _adapter.StopScanningForDevicesAsync();
        }
        finally
        {
            _adapter.DeviceDiscovered -= OnDiscovered;
        }

        // Windows の GattServiceProvider はカスタムサービスの UUID を
        // アドバタイズに載せない。よってここでは「接続してサービスを列挙する」でしか
        // 判定できない。**この経路に来る時点で 0x180A の絞り込みが外れている**ので、
        // 広告の形について何も仮定できない。
        //
        // **名前で絞ってはいけない。** PC 側は 31 バイトの枠に収めるため
        // IsDiscoverable=false で広告しており、名前を載せていない。
        // 名前のある端末だけを試すと、**自分の PC は絶対に候補に入らない**。
        // (実機で判明: まっさらな Galaxy Tab S9 FE で初回ペアリングが通らず、
        //  スキャンで見えていた RSSI=-46 の「名前なし」が PC 本体だった)
        //
        // 電波の強い順に試す。PC は目の前にあるはずなので上位に来る。
        var probeTargets = candidates.Values
            .OrderByDescending(d => d.Rssi)
            .Take(8)
            .ToList();

        Report($"{candidates.Count} 台を検出。うち {probeTargets.Count} 台に接続して確認します。");
        return await ProbeCandidatesAsync(probeTargets, ct);
    }

    /// <summary>
    /// 候補に順に繋いで、こちらのサービスを持っているか確かめる。
    /// 持っていればその <see cref="IDevice"/> をそのまま返す (接続は張ったまま)。
    /// </summary>
    async Task<IDevice> ProbeCandidatesAsync(List<IDevice> probeTargets, CancellationToken ct)
    {
        foreach (var d in probeTargets)
        {
            if (ct.IsCancellationRequested) break;
            Report($"  確認中: {d.Name ?? "(名前なし)"} {d.Id} (RSSI={d.Rssi})");
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));

                await _adapter.ConnectToDeviceAsync(
                    d, new ConnectParameters(false, true, ConnectionParameterSet.Balanced, CheckIsLeDeviceType), timeout.Token);

                var svc = await d.GetServiceAsync(CrkProtocol.ServiceUuid, timeout.Token);
                if (svc is null)
                {
                    // 古いキャッシュのせいでサービスが見えないことがある。捨てて一度だけ再試行する。
                    RefreshGattCache(d);
                    svc = await d.GetServiceAsync(CrkProtocol.ServiceUuid, timeout.Token);
                }
                if (svc is not null)
                {
                    Report($"  一致: {d.Name}");
                    return d;
                }

                Report("  サービスなし。切断します。");
                await _adapter.DisconnectDeviceAsync(d);
            }
            catch (Exception ex)
            {
                Report($"  確認失敗: {ex.Message}");
                try { await _adapter.DisconnectDeviceAsync(d); } catch { }
            }
        }

        Report("対象の PC が見つかりませんでした。");
        return null;
    }

    static bool AdvertisesOurService(IDevice device)
    {
        if (device.AdvertisementRecords is null) return false;

        foreach (var record in device.AdvertisementRecords)
        {
            if (record.Type is not (AdvertisementRecordType.UuidsComplete128Bit
                                    or AdvertisementRecordType.UuidsIncomplete128Bit))
                continue;

            var data = record.Data;
            if (data is null) continue;

            for (int offset = 0; offset + 16 <= data.Length; offset += 16)
            {
                var chunk = data.AsSpan(offset, 16);
                // BLE は 128bit UUID をリトルエンディアンで載せる。
                // 念のため両方の解釈で照合する。
                if (ToGuidLittleEndian(chunk) == CrkProtocol.ServiceUuid) return true;
                if (new Guid(chunk, bigEndian: true) == CrkProtocol.ServiceUuid) return true;
            }
        }
        return false;
    }

    static Guid ToGuidLittleEndian(ReadOnlySpan<byte> bytes)
    {
        Span<byte> reversed = stackalloc byte[16];
        for (int i = 0; i < 16; i++)
            reversed[i] = bytes[15 - i];
        return new Guid(reversed, bigEndian: true);
    }

    /// <summary>
    /// 応答を伴う読み取りで PC がまだ生きているか確かめる。
    /// 失敗したら接続を破棄して UI を未接続に戻す。
    /// </summary>
    /// <summary>
    /// PC アプリが生きているかを見る。
    ///
    /// **読みに行ってはいけない。** 以前は Info を読んで確かめていたが、
    /// Windows はアプリのプロセスが消えたあとも**正しい値で応答し続ける**ため、
    /// 読み取りが成功しても何も分からない (実測で 2 分半気づけなかった)。
    /// 代わりに「PC から届いたか」を見る。State はセッション鍵で封をされていて
    /// Windows には作れないので、届いた事実そのものが生存の証明になる。
    /// </summary>
    async void OnHeartbeatTick(object state)
    {
        if (_device is null || _sessionKey is null) return;

        var silence = DateTime.UtcNow - _lastStateAt;
        if (silence < StateSilenceLimit) return;

        Report($"PC から {silence.TotalSeconds:F0} 秒間なにも届いていません。切断します。");
        await DisconnectAsync();
    }

    /// <summary>Info の読み取り結果。**失敗の理由で後の扱いが変わる。**</summary>
    enum InfoResult
    {
        Ok,

        /// <summary>読めなかった。GATT キャッシュが古い見込みがあるので張り直す価値がある。</summary>
        Unreadable,

        /// <summary>読めたが版が違う。**張り直しても直らない。**</summary>
        VersionMismatch,
    }

    /// <summary>
    /// Info を読んで内容をログに出す。読めたかどうかを疎通確認としても使う。
    /// </summary>
    async Task<InfoResult> ReadInfoAsync(IService service, CancellationToken ct)
    {
        try
        {
            var info = await service.GetCharacteristicAsync(CrkProtocol.InfoUuid);
            if (info is null) return InfoResult.Unreadable;
            _info = info;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));

            var result = await info.ReadAsync(timeout.Token);
            var data = result.data;
            if (data is null || data.Length < 2) return InfoResult.Unreadable;

            // [0]=プロトコルバージョン [1]=プロファイル数 [2..]=PC名 (UTF-8)
            //
            // **グリッドサイズはここには来ない。** 0x10 が運ぶ。
            // PC は Info を認証より前に返すので、読んでいるのが誰なのか
            // 知りようがなく、デバイスごとの値を載せられない。
            int version = data[0];
            if (version != CrkProtocol.ProtocolVersion)
            {
                Report($"PC のプロトコルの版が違います (PC={version} / このアプリ={CrkProtocol.ProtocolVersion})。"
                       + "どちらかが古いので、両方を同じ版に更新してください。");
                _protocolMismatch = true;
                return InfoResult.VersionMismatch;
            }

            int profiles = data[1];
            string pcName = data.Length > 2
                ? System.Text.Encoding.UTF8.GetString(data, 2, data.Length - 2)
                : "(不明)";

            PcName = pcName;
            Report($"Info: version={version} profiles={profiles} pc={pcName}");
            return InfoResult.Ok;
        }
        catch (Exception ex)
        {
            Report($"Info の読み取りに失敗: {ex.Message}");
            return InfoResult.Unreadable;
        }
    }

    /// <summary>
    /// GATT のサービスキャッシュを捨てられる OS か (Phase 11 の下ごしらえ)。
    ///
    /// Android だけ。iOS には相当する手立てが無い
    /// (CoreBluetooth はキャッシュの破棄を公開していない)。
    /// **報告の文面をこれで変える。** していないことを
    /// 「しました」と出さないため。
    /// </summary>
    const bool GattCacheCanBeDropped =
#if ANDROID
        true;
#else
        false;
#endif

    /// <summary>
    /// Android の GATT サービスキャッシュを捨てる。
    /// BluetoothGatt.refresh() は公開 API ではないので、Java のリフレクション経由で呼ぶ。
    /// 端末やバージョンによっては塞がれているため、失敗しても処理は続ける。
    ///
    /// **Android 以外では何もしない。** それでも呼ぶ側は分岐しない。
    /// 2 度目の接続を試すこと自体には意味があるので (Phase 11 の下ごしらえ)。
    /// </summary>
#if ANDROID
    // Release のトリミングで Plugin.BLE の非公開フィールド _gatt が落とされないようにする。
    [System.Diagnostics.CodeAnalysis.DynamicDependency(
        System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.NonPublicFields,
        "Plugin.BLE.Android.Device", "Plugin.BLE")]
#endif
    static void RefreshGattCache(IDevice device)
    {
#if ANDROID
        try
        {
            var field = device.GetType().GetField("_gatt",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            if (field?.GetValue(device) is not Android.Bluetooth.BluetoothGatt gatt) return;

            var refresh = gatt.Class.GetMethod("refresh");
            refresh?.Invoke(gatt);
            System.Diagnostics.Debug.WriteLine("[BLE] GATT キャッシュを破棄しました");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[BLE] GATT キャッシュの破棄に失敗: {ex.Message}");
        }
#endif
    }

    void OnAuthUpdated(object sender, CharacteristicUpdatedEventArgs e)
    {
        var data = e.Characteristic.Value;
        if (data is null || data.Length == 0) return;

        var waiter = Volatile.Read(ref _authWaiter);
        if (waiter is null) return;

        // 待っている応答か、失敗の通知だけを拾う。取り違えると別の手順の
        // ペイロードを解釈してしまうので、opcode で必ず絞る。
        if (!waiter.Accepts(data[0])) return;

        Interlocked.CompareExchange(ref _authWaiter, null, waiter);
        waiter.Completion.TrySetResult(data);
        // 診断表示より先に待機中の認証処理へ応答を渡す。
        // 鍵の断片は長いので頭だけ出す (公開情報だが、ログが埋まる)。
        Report(data.Length > 24
            ? $"Auth 受信: {Convert.ToHexString(data, 0, 8)}… ({data.Length} バイト)"
            : $"Auth 受信: {Convert.ToHexString(data)}");
    }

    /// <summary>
    /// Auth へ書き込み、期待する opcode の通知が返るまで待つ。
    /// AuthFail (0x07) もここで返るので、呼び出し側が opcode を見て判断する。
    /// </summary>
    async Task<byte[]> ExchangeAuthAsync(byte[] request, byte expected, CancellationToken ct,
                                         bool acceptsPairResponse = false)
    {
        var waiter = new AuthWaiter { Expected = expected, AcceptsPairResponse = acceptsPairResponse };
        Interlocked.Exchange(ref _authWaiter, waiter);

        try
        {
            // 認証のやり取りは取りこぼすと詰まるので、ACK を待つ書き込みにする
            _auth.WriteType = CharacteristicWriteType.Default;
            var auth = _auth;
            return await AuthExchange.RunAsync(
                async token => { await auth.WriteAsync(request, token); },
                waiter.Completion.Task, TimeSpan.FromSeconds(15), ct);
        }
        finally
        {
            Interlocked.CompareExchange(ref _authWaiter, null, waiter);
        }
    }

    /// <summary>
    /// アプリ層ペアリングを行う (Goal.md「初回ペアリング」の手順 2〜3)。
    ///
    /// プロトコル v5 では P-256 ECDH + ML-KEM-768 のハイブリッド:
    ///   1. PC の鍵の束 (ECDH 公開鍵 || ML-KEM の公開鍵) を BLE で分割して読む
    ///   2. **QR に載っていたハッシュと照合する。** 合わなければ中断する
    ///   3. ML-KEM でカプセル化し、ECDH と合わせて PairingKey と確認コードを導出する
    ///   4. 自分の鍵の束 (ECDH 公開鍵 || 暗号文) と端末名を分割して送る
    /// 保存は呼び出し側がユーザーの目視確認を取ってから行う。
    /// </summary>
    public async Task<PairingOutcome> PairAsync(byte[] pcFingerprint, string deviceName, CancellationToken ct = default)
    {
        if (_auth is null)
            return PairingOutcome.Fail("Auth の characteristic が見つかりません。PC 側のアプリを起動し直してください。");

        int capacity = PairingTransfer.ChunkCapacity(_mtu);
        byte[] pairingKey = null;
        byte[] response;
        try
        {
            // 1. PC の鍵の束を読む
            var pcKeyBundle = new byte[CrkCrypto.PcKeyBundleSize];
            int received = 0;
            while (received < pcKeyBundle.Length)
            {
                byte[] frame = await ExchangeAuthAsync(
                    PairingTransfer.KeyRead(received), CrkProtocol.OpPairKeyChunk, ct, acceptsPairResponse: true);

                if (frame[0] == CrkProtocol.OpPairResponse && frame.Length >= 2)
                    return PairingOutcome.Fail(DescribePairStatus(frame[1]));

                if (!PairingTransfer.TryParseKeyChunk(frame, received, pcKeyBundle.Length, out byte[] chunk))
                    return PairingOutcome.Fail("PC から届いた鍵の断片が不正です。もう一度やり直してください。");

                chunk.CopyTo(pcKeyBundle, received);
                received += chunk.Length;
            }

            // 2. QR のハッシュと照合する。ここが PC を認証している唯一の箇所。
            //    BLE に割り込んだ相手が差し替えた鍵は、ここで必ず弾かれる。
            if (!CrkCrypto.FixedTimeEquals(CrkCrypto.Fingerprint(pcKeyBundle), pcFingerprint))
                return PairingOutcome.Fail(
                    "PC から届いた鍵が QR と一致しません。別の機器が割り込んでいる可能性があるため中止しました。");

            // 3. 鍵を導出する
            try
            {
                pairingKey = CrkCrypto.DerivePhonePairingKey(pcKeyBundle, out byte[] phoneKeyBundle);
                response = await UploadPairingAsync(
                    CrkProtocol.PairUploadPayload(phoneKeyBundle, deviceName), capacity, ct);
            }
            catch (ArgumentException ex)
            {
                // ML-KEM の公開鍵の係数が範囲外 / ECDH の点が曲線上に無い
                return PairingOutcome.Fail($"PC の鍵が不正です: {ex.Message}");
            }
            catch (CryptographicException ex)
            {
                return PairingOutcome.Fail($"鍵の導出に失敗しました: {ex.Message}");
            }
        }
        catch (OperationCanceledException)
        {
            Zero(pairingKey);
            return PairingOutcome.Fail("PC から応答がありません。PC 側で「デバイスの追加」の画面が開いているか確認してください。");
        }
        catch (Exception ex)
        {
            Zero(pairingKey);
            return PairingOutcome.Fail($"ペアリング要求の送信に失敗しました: {ex.Message}");
        }

        string failure = null;
        if (response is null || response.Length < 2 || response[0] != CrkProtocol.OpPairResponse)
            failure = "PC の応答が不正です。";
        else if (response[1] != CrkProtocol.PairOk)
            failure = DescribePairStatus(response[1]);
        else if (response.Length < 2 + 16)
            failure = "PC の応答にデバイスIDが含まれていません。";

        if (failure != null)
        {
            Zero(pairingKey);
            return PairingOutcome.Fail(failure);
        }

        return new PairingOutcome
        {
            Success = true,
            DeviceId = new Guid(response[2..18]),
            PairingKey = pairingKey,
            ConfirmCode = CrkCrypto.DeriveConfirmCode(pairingKey),
        };
    }

    /// <summary>
    /// 自分の鍵の束を分割して送る。途中の断片には ACK (次の offset) が返り、
    /// 最後の断片には PAIR_RESPONSE が返る。途中で失敗した場合も PAIR_RESPONSE が返る。
    /// </summary>
    async Task<byte[]> UploadPairingAsync(byte[] payload, int capacity, CancellationToken ct)
    {
        int offset = 0;
        while (true)
        {
            byte[] frame = PairingTransfer.Upload(payload, offset, capacity);
            int next = offset + frame.Length - PairingTransfer.ChunkHeaderSize;
            bool last = next >= payload.Length;

            byte[] reply = await ExchangeAuthAsync(
                frame, last ? CrkProtocol.OpPairResponse : CrkProtocol.OpPairUploadAck, ct,
                acceptsPairResponse: true);

            if (last || reply[0] != CrkProtocol.OpPairUploadAck) return reply;

            // PC が受け取った位置と食い違ったら続けない。取りこぼしを黙って埋めない。
            if (!PairingTransfer.TryParseUploadAck(reply, out int acked) || acked != next)
                return null;

            offset = next;
        }
    }

    static void Zero(byte[] secret)
    {
        if (secret != null) CryptographicOperations.ZeroMemory(secret);
    }

    static string DescribePairStatus(byte status) => status switch
    {
        CrkProtocol.PairNotPairing =>
            "PC がペアリングを受け付けていません。PC 側で「デバイスの追加」を開いてから読み取ってください。",
        CrkProtocol.PairBadRequest =>
            "PC がペアリング要求を受け付けませんでした。QR を読み直してください。",
        CrkProtocol.PairUnsupported =>
            "PC とスマホのアプリの版が合っていません。両方を最新にしてください。",
        _ => $"PC がペアリングを拒否しました (status=0x{status:X2})。",
    };

    /// <summary>
    /// 接続ごとのセッションを確立する (Goal.md「接続のたびのセッション確立」)。
    ///
    /// 長期鍵 (PairingKey) は線に流さない。双方の nonce から派生させた
    /// セッション鍵で HMAC を突き合わせ、互いに同じ長期鍵を持つことだけを示す。
    /// 手順 5 でこちらも PC を検証するので、偽の PC に繋がされても気付ける。
    /// </summary>
    public async Task<bool> EstablishSessionAsync(PairedPc pc, CancellationToken ct = default)
    {
        if (_auth is null)
        {
            Report("Auth の characteristic が無いのでセッションを確立できません。");
            return false;
        }
        if (pc?.PairingKey is null)
        {
            Report("ペアリング情報がありません。");
            return false;
        }

        ClearSessionKey();

        byte[] nonceClient = CrkCrypto.RandomBytes(CrkProtocol.NonceSize);
        byte[] sessionKey = null;

        try
        {
            // 1. HELLO -> 2. CHALLENGE
            var challenge = await ExchangeAuthAsync(
                CrkProtocol.Hello(pc.DeviceId, nonceClient), CrkProtocol.OpChallenge, ct);

            if (challenge[0] == CrkProtocol.OpAuthFail)
            {
                Report(CrkProtocol.DescribeAuthFail(challenge.Length > 1 ? challenge[1] : (byte)0));
                return false;
            }
            if (challenge.Length != CrkProtocol.ChallengeLength)
            {
                Report($"CHALLENGE の長さが不正です ({challenge.Length} バイト)。");
                return false;
            }

            byte[] nonceServer = challenge[1..];

            // 3. 双方で同じセッション鍵を導出する
            sessionKey = CrkCrypto.DeriveSessionKey(pc.PairingKey, nonceClient, nonceServer);

            // 4. CONFIRM -> 5. ACCEPT
            byte[] clientMac = CrkCrypto.ComputeConfirmMac(sessionKey, "client", nonceClient, nonceServer);
            var accept = await ExchangeAuthAsync(
                CrkProtocol.Confirm(clientMac), CrkProtocol.OpAccept, ct);

            if (accept[0] == CrkProtocol.OpAuthFail)
            {
                Report(CrkProtocol.DescribeAuthFail(accept.Length > 1 ? accept[1] : (byte)0));
                return false;
            }
            if (accept.Length != CrkProtocol.AcceptLength)
            {
                Report($"ACCEPT の長さが不正です ({accept.Length} バイト)。");
                return false;
            }

            byte[] expected = CrkCrypto.ComputeConfirmMac(sessionKey, "server", nonceClient, nonceServer);

            // 比較は必ず定数時間で行う
            if (!CrkCrypto.FixedTimeEquals(expected, accept.AsSpan(1)))
            {
                Report("PC の応答を検証できませんでした。偽の PC に接続している可能性があります。");
                return false;
            }

            _sessionKey = sessionKey;
            sessionKey = null;   // 下の finally で消さない
            ConnectionStateChanged?.Invoke();
            Report("セッションを確立しました。");
            return true;
        }
        catch (OperationCanceledException)
        {
            Report("PC からセッションの応答がありません。");
            return false;
        }
        catch (Exception ex)
        {
            Report($"セッションの確立に失敗: {ex.Message}");
            return false;
        }
        finally
        {
            if (sessionKey is not null)
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(sessionKey);
        }
    }

    void ClearSessionKey()
    {
        // セッション鍵が変わるのでカウンタも 0 に戻してよい。
        // (鍵が同じままカウンタだけ巻き戻すのは絶対に駄目)
        _sendCounter = 0;
        lock (_receiveGate) _lastReceivedCounter = 0;

        if (_sessionKey is null) return;
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(_sessionKey);
        _sessionKey = null;
    }

    void OnStateUpdated(object sender, CharacteristicUpdatedEventArgs e)
    {
        var frame = e.Characteristic.Value;
        if (frame is null || frame.Length == 0) return;

        var key = _sessionKey;
        if (key is null)
        {
            Report("セッション未確立のまま State が届いたので破棄しました。");
            return;
        }

        if (!CrkCrypto.TryOpen(key, CrkCrypto.DirectionState, frame, out var data, out var counter))
        {
            Report("State を復号できませんでした。破棄します。");
            return;
        }

        // 同じカウンタの再送は必ず捨てる。盗み見たフレームの流し直しを防ぐ。
        lock (_receiveGate)
        {
            if (counter <= _lastReceivedCounter)
            {
                Report($"巻き戻った State を破棄しました (counter={counter}, 直前={_lastReceivedCounter})。");
                return;
            }
            _lastReceivedCounter = counter;
        }

        // **ここが生存確認そのもの。** 復号できた = PC アプリが生きていて
        // セッション鍵を持っている。生存通知に限らず、どのフレームでもよい。
        _lastStateAt = DateTime.UtcNow;

        // 生存通知は 3 秒ごとに来る。ログに出すと他が流れて読めなくなる。
        if (data.Length == 1 && data[0] == CrkProtocol.OpAlive) return;

        Report($"State 受信: {Convert.ToHexString(data)}");
        StateReceived?.Invoke(data);
    }

    /// <summary>ボタン押下 / 離しを送る。レイテンシ計測のため所要時間も出す。</summary>
    public async Task SendButtonAsync(int profile, int buttonId, bool pressed)
    {
        if (!IsConnected) return;

        var key = (profile, buttonId);
        lock (_held)
        {
            if (pressed) _held.Add(key);
            else _held.Remove(key);
        }

        try
        {
            var payload = CrkProtocol.ButtonEvent(profile, buttonId, pressed);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            await WriteControlAsync(payload);
            sw.Stop();
            Report($"送信 profile={profile} button={buttonId} {(pressed ? "press" : "release")} ({sw.Elapsed.TotalMilliseconds:F1}ms)");

            if (!pressed)
            {
                // WriteWithoutResponse は ACK が無いので取りこぼしうる。
                // release が落ちるとキーが押しっぱなしになるため保険で二重に送る。
                // PC 側は二重の release を無視する。
                await Task.Delay(20);
                await WriteControlAsync(payload);
            }
        }
        catch (Exception ex)
        {
            Report($"送信に失敗: {ex.Message}");
        }
    }

    /// <summary>
    /// スライダーの絶対値を送る (Phase 6c)。
    /// 取りこぼしても次の値で自己修復するので、ボタンのような二重送信はしない。
    /// </summary>
    public async Task SendSliderAbsoluteAsync(int profile, int sliderId, byte value)
    {
        if (!IsConnected) return;
        try
        {
            await WriteControlAsync(CrkProtocol.SliderAbsolute(profile, sliderId, value));
        }
        catch (Exception ex)
        {
            Report($"スライダーの送信に失敗: {ex.Message}");
        }
    }

    /// <summary>
    /// スライダーの相対値を送る (Phase 6c)。
    ///
    /// **落ちた分はそのままズレとして残る** (絶対値と違って自己修復しない)。
    /// それでも二重送信はしない。重複すると 2 倍動いてしまい、
    /// 取りこぼしより厄介なため。
    /// </summary>
    public async Task SendSliderDeltaAsync(int profile, int sliderId, sbyte delta)
    {
        if (!IsConnected) return;
        try
        {
            await WriteControlAsync(CrkProtocol.SliderDelta(profile, sliderId, delta));
        }
        catch (Exception ex)
        {
            Report($"スライダーの送信に失敗: {ex.Message}");
        }
    }

    /// <summary>
    /// 押しっぱなしのボタンについて press を再送する。
    /// PC 側はこれでタイムスタンプを更新し、ウォッチドッグの発動を先送りする。
    /// </summary>
    async void OnKeepaliveTick(object state)
    {
        if (!IsConnected) return;

        (int Profile, int ButtonId)[] held;
        lock (_held)
        {
            if (_held.Count == 0) return;
            held = _held.ToArray();
        }

        foreach (var (profile, buttonId) in held)
        {
            try
            {
                await WriteControlAsync(CrkProtocol.ButtonEvent(profile, buttonId, true));
            }
            catch (Exception ex)
            {
                Report($"キープアライブの送信に失敗: {ex.Message}");
                return;
            }
        }
    }

    /// <summary>
    /// Control を暗号化して送る。
    ///
    /// キープアライブと UI からの送信が重ならないよう直列化する。
    /// この直列化は取りこぼし対策であると同時に、**カウンタが飛び番・重複しないための
    /// 保証**でもある。Control を送る経路はすべてここを通すこと。
    /// </summary>
    async Task WriteControlAsync(byte[] payload)
    {
        await _writeLock.WaitAsync();
        try
        {
            var key = _sessionKey;
            if (key is null)
            {
                Report("セッションが確立していないので送信しません。");
                return;
            }

            // ここまで来ることはまずないが、カウンタを一周させると nonce が
            // 再利用されて鍵が破れる。回るくらいなら送らない。
            if (_sendCounter == ulong.MaxValue)
            {
                Report("Control のカウンタが上限に達しました。繋ぎ直してください。");
                return;
            }

            await _control.WriteAsync(
                CrkCrypto.Seal(key, CrkCrypto.DirectionControl, ++_sendCounter, payload));
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task SendProfileChangeAsync(int profile)
    {
        if (!IsConnected) return;

        try
        {
            // 以前はここだけ _writeLock を通さず直接書いていた。Phase 5d 以降は
            // カウンタの採番がずれて nonce の再利用に繋がるので、必ず経路を揃える。
            await WriteControlAsync(CrkProtocol.ProfileChange(profile));
            Report($"送信 プロファイル切替 -> {profile}");
        }
        catch (Exception ex)
        {
            Report($"送信に失敗: {ex.Message}");
        }
    }

    public async Task DisconnectAsync()
    {
        try
        {
            if (_state is not null)
                await _state.StopUpdatesAsync();
            if (_device is not null)
                await _adapter.DisconnectDeviceAsync(_device);
        }
        catch (Exception ex)
        {
            Report($"切断時の例外: {ex.Message}");
        }
        finally
        {
            Cleanup();

            // **ここで自分から知らせる。** アダプタの切断イベントは
            // 上がらないことがある (生存通知の途絶で切ったときに実測。
            // DisconnectDeviceAsync が GattStatus: 1 で投げて、
            // DeviceDisconnected は一度も発火しなかった)。
            // それに頼ると自動再接続が始まらない。
            // 二重に上がっても、受け取る側が輪の二重起動を弾くので害は無い。
            Disconnected?.Invoke();
        }
    }

    void Cleanup()
    {
        _keepalive?.Dispose();
        _keepalive = null;
        _heartbeat?.Dispose();
        _heartbeat = null;
        lock (_held) _held.Clear();

        if (_state is not null)
            _state.ValueUpdated -= OnStateUpdated;
        if (_auth is not null)
            _auth.ValueUpdated -= OnAuthUpdated;

        // ペアリング待ちのまま切れたら、待っている側を止める
        Interlocked.Exchange(ref _authWaiter, null)?.Completion.TrySetCanceled();

        // 切断したらセッション鍵は捨てる。繋ぎ直したら 1 から張り直す。
        ClearSessionKey();
        ConnectedAddress = null;

        _state = null;
        _control = null;
        _info = null;
        _auth = null;
        _device = null;

        // 状態通知は診断ログの購読・表示に依存させない。
        ConnectionStateChanged?.Invoke();
        Log?.Invoke("未接続になりました。");
    }
}
