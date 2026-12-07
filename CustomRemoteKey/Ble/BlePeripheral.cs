using CustomRemoteKey.Ble.Security;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

namespace CustomRemoteKey.Ble
{
    internal sealed class ButtonEventArgs : EventArgs
    {
        /// <summary>
        /// 送ってきたスマホのデバイスID (Phase 6d)。
        /// **どのデバイスの設定で解決するかはこれで決める。**
        /// UI で選んでいるデバイスとは限らない。
        /// </summary>
        public Guid DeviceId { get; }

        public int Profile { get; }
        public int ButtonId { get; }
        public bool Pressed { get; }

        public ButtonEventArgs(Guid deviceId, int profile, int buttonId, bool pressed)
        {
            DeviceId = deviceId;
            Profile = profile;
            ButtonId = buttonId;
            Pressed = pressed;
        }
    }

    /// <summary>スマホからのプロファイル切り替え要求 (Phase 6d で送信元を持たせた)。</summary>
    internal sealed class ProfileChangeEventArgs : EventArgs
    {
        public Guid DeviceId { get; }
        public int Profile { get; }

        public ProfileChangeEventArgs(Guid deviceId, int profile)
        {
            DeviceId = deviceId;
            Profile = profile;
        }
    }

    /// <summary>
    /// ペアリング要求に対する PC 側の判断。
    /// </summary>
    internal readonly struct PairingResult
    {
        public byte Status { get; }
        public Guid DeviceId { get; }

        PairingResult(byte status, Guid deviceId)
        {
            Status = status;
            DeviceId = deviceId;
        }

        public static PairingResult Accept(Guid deviceId) => new PairingResult(CrkProtocol.PairOk, deviceId);
        public static PairingResult Reject(byte status) => new PairingResult(status, Guid.Empty);
    }

    /// <summary>スマホから届いたスライダーの操作 (Phase 6c)。</summary>
    internal sealed class SliderEventArgs : EventArgs
    {
        /// <summary>送ってきたスマホのデバイスID (Phase 6d)。</summary>
        public Guid DeviceId { get; private set; }

        public int Profile { get; private set; }
        public int SliderId { get; private set; }

        /// <summary>絶対値なら 0-255、相対値なら未使用。</summary>
        public byte Value { get; private set; }

        /// <summary>相対値の差分。絶対値なら未使用。</summary>
        public sbyte DeltaValue { get; private set; }

        /// <summary>true なら相対値 (delta)、false なら絶対値。</summary>
        public bool IsDelta { get; private set; }

        public static SliderEventArgs Absolute(Guid deviceId, int profile, int sliderId, byte value) =>
            new SliderEventArgs
            {
                DeviceId = deviceId, Profile = profile, SliderId = sliderId,
                Value = value, IsDelta = false
            };

        public static SliderEventArgs Delta(Guid deviceId, int profile, int sliderId, sbyte delta) =>
            new SliderEventArgs
            {
                DeviceId = deviceId, Profile = profile, SliderId = sliderId,
                DeltaValue = delta, IsDelta = true
            };
    }

    /// <summary>
    /// 接続してきたスマホ 1 台分のセッション状態 (Phase 5c)。
    ///
    /// CONFIRM の検証が通るまで <see cref="IsAuthenticated"/> は false のままで、
    /// その間の Control への書き込みはすべて捨てる。
    /// </summary>
    internal sealed class ClientSession : ControlReceiveState
    {
        /// <summary>GattSession.DeviceId.Id。接続してきた相手を識別する。</summary>
        public string Key { get; set; }

        /// <summary>スマホが HELLO で名乗ったデバイスID。</summary>
        public Guid DeviceId { get; set; }

        public byte[] NonceClient { get; set; }
        public byte[] NonceServer { get; set; }
        public byte[] SessionKey { get; set; }
        public bool IsAuthenticated { get; set; }

        /// <summary>連続した認証失敗の回数。成功したら 0 に戻す。</summary>
        public int Failures { get; set; }

        /// <summary>失敗が続いたときの締め出し期限。</summary>
        public DateTime BlockedUntil { get; set; }

        /// <summary>切断を検知するために保持する。二重に購読しないよう印も持つ。</summary>
        public bool Watched { get; set; }

        /// <summary>
        /// この接続で交渉できた MTU (Phase 6a)。State に載る長さがこれで決まる。
        /// 既定の 23 は「交渉前」を表す。スマホは接続直後に 247 を要求する。
        /// </summary>
        public int MaxPduSize { get; set; } = 23;

        /// <summary>
        /// 次に State を送るときのカウンタ。送信のたびに増やす。
        /// **同じセッション鍵で同じ値を二度使うと GCM が破れる**ので、
        /// 増やすところと暗号化するところは必ず <see cref="Gate"/> の中で行う。
        /// </summary>
        public ulong SendCounter { get; set; }

        /// <summary>穴の期限を張ってあるか。二重に張らないための印。</summary>
        public bool GapDeadlineArmed { get; set; }

        /// <summary>鍵とカウンタを触るときのロック。</summary>
        public object Gate { get; } = new object();

        /// <summary>
        /// この接続の Control を、<c>WriteRequested</c> が上がってきた順に処理するための鎖。
        ///
        /// これが無いと、ハンドラが <c>GetRequestAsync()</c> を待つ間に次のハンドラが
        /// 走れてしまう。先に処理された方がカウンタを進めるので、**後から処理された
        /// 古い方がリプレイとして捨てられ、押下が握り潰される**。
        /// ハンドラに入った時点 (await をまたぐ前) でここに繋げば、どのスレッドで
        /// 再開しても処理の順番は入ってきた順のままになる。
        ///
        /// **これは必要だが十分ではない。** 「WriteRequested が届いた順に上がってくる」
        /// という前提は実測で否定された (2361 フレーム中 1 件、隣り合う 2 つが
        /// 入れ替わってハンドラに入ってきた)。入った順を忠実に守るだけなので、
        /// **その順序自体が狂っている分は鎖では直せない。**
        /// そちらは <see cref="NextExpected"/> の並べ替えで直す。
        ///
        /// 鎖はそれでもなお要る。並べ替えの列を触る順と、流す順を一本にするため。
        /// </summary>
        public Task ControlChain { get; set; } = Task.CompletedTask;

        /// <summary><see cref="ControlChain"/> を繋ぎ替えるときのロック。</summary>
        public object ChainGate { get; } = new object();

        public void ResetKeys()
        {
            if (SessionKey != null) CryptographicOperations.ZeroMemory(SessionKey);
            SessionKey = null;
            NonceClient = null;
            NonceServer = null;
            IsAuthenticated = false;

            // セッション鍵が変わるのでカウンタも 0 に戻してよい。
            // (鍵が同じままカウンタだけ巻き戻すのは絶対に駄目)
            SendCounter = 0;
            HighestReceivedCounter = 0;
            ReceivedWindow = 0;
            NextExpected = 0;
            Pending.Clear();

            // GapDeadlineArmed は触らない。飛んでいる期限のタスクが自分で下ろす。
            // ここで下ろすと二重に張れてしまう。
        }
    }

    /// <summary>
    /// BLE の Peripheral (GATT サーバ)。スマホ (Central) からの接続を受ける。
    ///
    /// Phase 2a/2b のスパイクで検証した内容を本体に移植したもの。
    /// Auth ではペアリング (5b) とセッション確立 (5c) を扱う。
    /// Control/State の暗号化 (5d) はまだ。
    /// </summary>
    internal sealed class BlePeripheral : IPhoneStateTransport
    {
        /// <summary>
        /// 生存通知 (0x17) を送る間隔。スマホは 12 秒来なければ切るので、
        /// **その 1/3 以下に保つこと。** 1 回落ちても切られない余裕を残す。
        /// </summary>
        static readonly TimeSpan AliveInterval = TimeSpan.FromSeconds(3);

        /// <summary>
        /// 並べ替えで穴が埋まるのを待つ上限。過ぎたら諦めて先へ進む。
        /// 入れ替わりは同じ塊で届いた隣同士なので、実際の待ち時間はほぼ 0。
        /// ここが効くのは**本当にフレームが落ちたとき**だけ。
        /// </summary>
        static readonly TimeSpan ReorderDeadline = TimeSpan.FromMilliseconds(40);

        /// <summary>
        /// 並べ替えで抱えておく上限。溜まりすぎたら期限を待たずに諦める。
        /// 揺らぎを吸うための仕組みであって、溜め込むためのものではない。
        /// </summary>
        const int ReorderCapacity = 16;

        GattServiceProvider _provider;
        GattLocalCharacteristic _state;
        GattLocalCharacteristic _auth;
        byte[] _infoPayload;

        /// <summary>
        /// ペアリング画面が開いている間だけ設定される。受け取ったスマホの鍵の束
        /// (PhoneKeyBundle) と端末名を渡し、戻り値をそのまま PAIR_RESPONSE として返す。
        /// null のときはペアリング要求を拒否する。
        /// </summary>
        Func<byte[], string, PairingResult> _pairingHandler;

        /// <summary>ペアリング中に配る PC の鍵の束 (公開情報)。QR にはこのハッシュが載る。</summary>
        byte[] _pairingKeyBundle;

        /// <summary>
        /// スマホから分割して届く鍵の束を組み立てる。<see cref="_pairingGate"/> で守る。
        /// 組み立て中の接続 (<see cref="_uploadOwner"/>) 以外からの続きは受け付けない。
        /// </summary>
        readonly PairingUploadAssembler _upload =
            new PairingUploadAssembler(PairingTransfer.MinUploadLength, PairingTransfer.MaxUploadLength);
        string _uploadOwner;
        readonly object _pairingGate = new object();

        /// <summary>
        /// 接続中のスマホごとのセッション状態。GattSession.DeviceId.Id で引く。
        /// BLE のイベントは任意のスレッドから来るので必ずロックして触る。
        /// </summary>
        readonly Dictionary<string, ClientSession> _sessions = new Dictionary<string, ClientSession>();

        /// <summary>
        /// デバイスIDから PairingKey を引く。設定ファイルを持っている MainWindow が渡す。
        /// 見つからなければ null を返すこと。
        /// </summary>
        Func<Guid, byte[]> _pairingKeyResolver;

        /// <summary>この PC の BLE アドレス。ペアリング QR に載せる。</summary>
        public ulong BluetoothAddress { get; private set; }

        public bool IsPairing => _pairingHandler != null;

        public event EventHandler<ButtonEventArgs> ButtonEvent;

        /// <summary>セッションの確立に成功したとき。引数はスマホのデバイスID。</summary>
        public event EventHandler<Guid> SessionEstablished;
        public event EventHandler<ProfileChangeEventArgs> ProfileChangeRequested;

        /// <summary>スマホでスライダーが動かされたとき (Phase 6c)。</summary>
        public event EventHandler<SliderEventArgs> SliderEvent;
        public event EventHandler<string> Log;

        /// <summary>
        /// スマホからレイアウトの再送を要求されたとき。接続確立ごとに必ず来る。
        /// 引数は要求してきたスマホのデバイスID (Phase 6d)。
        /// **そのデバイスの設定を、そのデバイスにだけ送ること。**
        /// </summary>
        public event EventHandler<Guid> LayoutRequested;

        public bool IsRunning { get; private set; }

        /// <summary>
        /// このデバイスへ送るときに実際に使える MTU (Phase 6a、6d で宛先ごとにした)。
        ///
        /// 6c までは「全員に同じフレームを配るので一番狭い相手に合わせる」値だった。
        /// 6d で宛先を絞ったのでその前提が消え、**相手の MTU だけを見る**。
        /// 同じデバイスの接続が複数残っていたら念のため小さい方に合わせる。
        /// 該当する認証済みの接続が無ければ 0。
        /// </summary>
        /// <summary>
        /// 今つながっている認証済みデバイスの一覧 (Phase 6e)。
        ///
        /// 音量の現在値 (0x15) を返すのに使う。**送り先ごとに中身が違う**ので、
        /// 呼び出し側はここで得た ID ごとに設定を引き直すこと。
        /// 同じデバイスの接続が複数残っていても 1 度しか出さない。
        /// </summary>
        public List<Guid> AuthenticatedDeviceIds()
        {
            var ids = new List<Guid>();
            lock (_sessions)
            {
                foreach (var session in _sessions.Values)
                {
                    if (!session.IsAuthenticated) continue;
                    if (ids.Contains(session.DeviceId)) continue;
                    ids.Add(session.DeviceId);
                }
            }
            return ids;
        }

        public int PduSizeFor(Guid deviceId)
        {
            int min = 0;
            lock (_sessions)
            {
                foreach (var session in _sessions.Values)
                {
                    if (!session.IsAuthenticated) continue;
                    if (session.DeviceId != deviceId) continue;
                    if (min == 0 || session.MaxPduSize < min) min = session.MaxPduSize;
                }
            }
            return min;
        }

        void Report(string message)
        {
            Debug.WriteLine("[BLE] " + message);
            Log?.Invoke(this, message);
        }

        /// <summary>
        /// GATT サーバを立ててアドバタイズを開始する。
        /// </summary>
        /// <param name="infoPayload">Info characteristic が返す静的な値。</param>
        public async Task<bool> StartAsync(byte[] infoPayload)
        {
            if (IsRunning) return true;

            var adapter = await BluetoothAdapter.GetDefaultAsync();
            if (adapter == null)
            {
                Report("Bluetooth アダプタが見つかりません。");
                return false;
            }
            if (!adapter.IsLowEnergySupported)
            {
                Report("このアダプタは BLE に対応していません。");
                return false;
            }
            if (!adapter.IsPeripheralRoleSupported)
            {
                Report("このアダプタは Peripheral ロールに対応していません。");
                return false;
            }
            BluetoothAddress = adapter.BluetoothAddress;

            var createResult = await GattServiceProvider.CreateAsync(CrkProtocol.ServiceUuid);
            if (createResult.Error != BluetoothError.Success)
            {
                Report("サービスの作成に失敗: " + createResult.Error);
                return false;
            }
            _provider = createResult.ServiceProvider;

            try
            {
                await CreateCharacteristicsAsync(infoPayload);
            }
            catch (Exception ex)
            {
                Report("Characteristic の作成に失敗: " + ex.Message);
                _provider = null;
                return false;
            }

            _provider.AdvertisementStatusChanged += (sender, args) =>
            {
                // AdvertisementStatus は正常時も Created のままで Started にならない。
                // 健全性の判定には使えないので、Aborted だけを異常として扱う。
                if (sender.AdvertisementStatus == GattServiceProviderAdvertisementStatus.Aborted)
                {
                    Report("アドバタイズが中断されました。BLE アドバタイズの枠を" +
                           "他のアプリ (Google クイック共有・スマートフォン連携など) が" +
                           "使っている可能性があります。");
                }
            };

            try
            {
                // IsDiscoverable=true にすると 31 バイトのアドバタイズ枠を超えて
                // Aborted になる。名前は載せない。
                _provider.StartAdvertising(new GattServiceProviderAdvertisingParameters
                {
                    IsConnectable = true,
                    IsDiscoverable = false,
                });
            }
            catch (Exception ex)
            {
                Report("アドバタイズの開始に失敗: " + ex.Message);
                _provider = null;
                return false;
            }

            IsRunning = true;

            // 生存通知。認証済みの相手にだけ流れる。
            _aliveTimer = new System.Threading.Timer(
                OnAliveTick, null, AliveInterval, AliveInterval);

            Report("BLE サーバを開始しました。");
            return true;
        }

        System.Threading.Timer _aliveTimer;

        /// <summary>
        /// 認証済みのセッションに生存通知を送る。
        ///
        /// **読み取りではなく通知でなければならない。** Windows はアプリが
        /// 落ちても Info の読み取りに正しい値で応答し続けるので、
        /// スマホ側から「読んで確かめる」方法では死を検知できない
        /// (Goal.md「PC アプリの死をどう検知するか」)。
        /// </summary>
        async void OnAliveTick(object state)
        {
            try
            {
                if (!IsRunning) return;

                var targets = new HashSet<Guid>();
                lock (_sessions)
                {
                    foreach (var session in _sessions.Values)
                        if (session.IsAuthenticated && session.DeviceId != Guid.Empty)
                            targets.Add(session.DeviceId);
                }

                foreach (var target in targets)
                    await NotifyStateAsync(CrkProtocol.Alive(), target);
            }
            catch (Exception ex)
            {
                // ここで落ちるとタイマーごと死ぬ。生存通知が止まると
                // スマホは 12 秒で切ってしまうので、握り潰してでも続ける。
                Report("生存通知で例外: " + ex.Message);
            }
        }

        async Task CreateCharacteristicsAsync(byte[] infoPayload)
        {
            _auth = await AddCharacteristicAsync(CrkProtocol.AuthUuid, "Auth",
                new GattLocalCharacteristicParameters
                {
                    CharacteristicProperties = GattCharacteristicProperties.Write | GattCharacteristicProperties.Notify,
                    WriteProtectionLevel = GattProtectionLevel.Plain,
                    ReadProtectionLevel = GattProtectionLevel.Plain,
                    UserDescription = "Auth",
                });
            _auth.WriteRequested += OnAuthWriteRequested;

            var control = await AddCharacteristicAsync(CrkProtocol.ControlUuid, "Control",
                new GattLocalCharacteristicParameters
                {
                    CharacteristicProperties = GattCharacteristicProperties.WriteWithoutResponse | GattCharacteristicProperties.Write,
                    WriteProtectionLevel = GattProtectionLevel.Plain,
                    UserDescription = "Control",
                });
            control.WriteRequested += OnControlWriteRequested;

            _state = await AddCharacteristicAsync(CrkProtocol.StateUuid, "State",
                new GattLocalCharacteristicParameters
                {
                    CharacteristicProperties = GattCharacteristicProperties.Notify,
                    ReadProtectionLevel = GattProtectionLevel.Plain,
                    UserDescription = "State",
                });
            _state.SubscribedClientsChanged += (sender, args) =>
            {
                // 購読を検知してもレイアウトは送らない。購読は認証より前に済むので、
                // ここで送ると未認証の相手にボタン名が渡ってしまう。
                // Windows はスマホの異常終了を検知できず再購読でも発火しないので、
                // どのみち接続の判定には使えない。診断のためにログだけ残す。
                Report(string.Format("購読クライアント数: {0}", sender.SubscribedClients.Count));
            };

            // StaticValue は使わない。StaticValue にすると Windows の Bluetooth スタックが
            // 代わりに応答してしまい、本体プロセスが落ちても読み取りが成功する。
            // スマホ側はこの読み取りを生存確認に使うので、必ずアプリ自身が応答すること。
            _infoPayload = infoPayload;
            var info = await AddCharacteristicAsync(CrkProtocol.InfoUuid, "Info",
                new GattLocalCharacteristicParameters
                {
                    CharacteristicProperties = GattCharacteristicProperties.Read,
                    ReadProtectionLevel = GattProtectionLevel.Plain,
                    UserDescription = "Info",
                });
            info.ReadRequested += OnInfoReadRequested;
        }

        async Task<GattLocalCharacteristic> AddCharacteristicAsync(
            Guid uuid, string name, GattLocalCharacteristicParameters parameters)
        {
            var result = await _provider.Service.CreateCharacteristicAsync(uuid, parameters);
            if (result.Error != BluetoothError.Success)
                throw new InvalidOperationException(string.Format("{0} ({1}): {2}", name, uuid, result.Error));
            return result.Characteristic;
        }

        async void OnInfoReadRequested(GattLocalCharacteristic sender, GattReadRequestedEventArgs args)
        {
            var deferral = args.GetDeferral();
            try
            {
                var request = await args.GetRequestAsync();
                request.RespondWithValue(ToBuffer(_infoPayload));
            }
            catch (Exception ex)
            {
                Report("Info の読み取りで例外: " + ex.Message);
            }
            finally
            {
                deferral.Complete();
            }
        }

        /// <summary>
        /// デバイスIDから PairingKey を引く関数を差し込む。
        /// これが無いとセッションは一切張れない (= Control も一切通らない)。
        /// </summary>
        public void SetPairingKeyResolver(Func<Guid, byte[]> resolver)
        {
            _pairingKeyResolver = resolver;
        }

        /// <summary>
        /// ペアリングの受け入れを開始する。ペアリング画面が開いている間だけ有効。
        /// <paramref name="pcKeyBundle"/> はスマホに配る PC の鍵の束 (公開情報)。
        /// ハンドラは (スマホの鍵の束, スマホが名乗った端末名) を受け取り、
        /// 受理するかどうかと採番したデバイスIDを返す。
        /// </summary>
        public void BeginPairing(byte[] pcKeyBundle, Func<byte[], string, PairingResult> handler)
        {
            if (pcKeyBundle == null || pcKeyBundle.Length != CrkCrypto.PcKeyBundleSize)
                throw new ArgumentException("PC の鍵の束の長さが不正です。", nameof(pcKeyBundle));

            lock (_pairingGate)
            {
                _upload.Clear();
                _uploadOwner = null;
                _pairingKeyBundle = pcKeyBundle;
                _pairingHandler = handler;
            }
            Report("ペアリングの受け入れを開始しました。");
        }

        public void EndPairing()
        {
            lock (_pairingGate)
            {
                _upload.Clear();
                _uploadOwner = null;
                if (_pairingHandler == null) return;
                _pairingHandler = null;
                _pairingKeyBundle = null;
            }
            Report("ペアリングの受け入れを終了しました。");
        }

        async void OnAuthWriteRequested(GattLocalCharacteristic sender, GattWriteRequestedEventArgs args)
        {
            byte[] data = null;

            // await をまたぐ前に取り出す。誰からの書き込みかはここでしか分からない。
            var gattSession = args.Session;

            // 応答の Notify は deferral を閉じてから出す。書き込みの処理中に
            // 同じ characteristic へ通知を投げると、スタックの中で待ち合わせる恐れがある。
            var deferral = args.GetDeferral();
            try
            {
                var request = await args.GetRequestAsync();
                data = ToBytes(request.Value);

                if (request.Option == GattWriteOption.WriteWithResponse)
                    request.Respond();
            }
            catch (Exception ex)
            {
                Report("Auth の受信で例外: " + ex.Message);
            }
            finally
            {
                deferral.Complete();
            }

            if (data == null || data.Length < 1)
            {
                Report("Auth の内容が空です。");
                return;
            }

            try
            {
                switch (data[0])
                {
                    case CrkProtocol.OpPairRequestV1:
                        // ECDH だけのペアリングは受け付けない。古いスマホアプリにはこれで伝わる。
                        Report("廃止した v1 のペアリング要求を拒否しました。スマホのアプリを更新してください。");
                        await NotifyAuthAsync(CrkProtocol.PairResponse(CrkProtocol.PairUnsupported), gattSession);
                        break;
                    case CrkProtocol.OpPairKeyRead:
                        await HandlePairKeyReadAsync(gattSession, data);
                        break;
                    case CrkProtocol.OpPairUpload:
                        await HandlePairUploadAsync(gattSession, data);
                        break;
                    case CrkProtocol.OpHello:
                        await HandleHelloAsync(gattSession, data);
                        break;
                    case CrkProtocol.OpConfirm:
                        await HandleConfirmAsync(gattSession, data);
                        break;
                    default:
                        Report(string.Format("未対応の Auth opcode: 0x{0:X2}", data[0]));
                        break;
                }
            }
            catch (Exception ex)
            {
                Report("Auth の処理で例外: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------
        // Phase 5c: セッション確立
        // ------------------------------------------------------------------

        /// <summary>
        /// HELLO を受けて CHALLENGE を返す。ここではまだ認証済みにしない。
        /// </summary>
        async Task HandleHelloAsync(GattSession gattSession, byte[] data)
        {
            string key = SessionKeyOf(gattSession);
            var session = GetOrCreateSession(key, gattSession);

            if (IsBlocked(session))
            {
                Report("失敗が続いているため、セッション要求を受け付けません。");
                await NotifyAuthAsync(CrkProtocol.AuthFail(CrkProtocol.AuthTooManyFailures), gattSession);
                return;
            }

            if (data.Length != CrkProtocol.HelloLength)
            {
                Report(string.Format("HELLO の長さが不正です ({0} バイト)。", data.Length));
                await RejectAsync(session, gattSession, CrkProtocol.AuthBadRequest);
                return;
            }

            // 張り直しは常に 1 からやり直す。前のセッション鍵は必ず捨てる。
            session.ResetKeys();

            var idBytes = new byte[CrkProtocol.DeviceIdSize];
            Array.Copy(data, 1, idBytes, 0, idBytes.Length);
            var deviceId = new Guid(idBytes);

            byte[] pairingKey = null;
            try
            {
                pairingKey = _pairingKeyResolver?.Invoke(deviceId);
            }
            catch (Exception ex)
            {
                Report("PairingKey の取得で例外: " + ex.Message);
            }

            if (pairingKey == null)
            {
                Report(string.Format("知らないデバイスID からの HELLO です: {0}", deviceId));
                await RejectAsync(session, gattSession, CrkProtocol.AuthUnknownDevice);
                return;
            }

            var nonceClient = new byte[CrkProtocol.NonceSize];
            Array.Copy(data, 1 + CrkProtocol.DeviceIdSize, nonceClient, 0, nonceClient.Length);
            byte[] nonceServer = CrkCrypto.RandomBytes(CrkProtocol.NonceSize);

            try
            {
                byte[] sessionKey = CrkCrypto.DeriveSessionKey(pairingKey, nonceClient, nonceServer);
                lock (session.Gate)
                {
                    session.DeviceId = deviceId;
                    session.NonceClient = nonceClient;
                    session.NonceServer = nonceServer;
                    session.SessionKey = sessionKey;
                    session.SendCounter = 0;
                    session.HighestReceivedCounter = 0;
                    session.ReceivedWindow = 0;
                    session.NextExpected = 0;
                    session.Pending.Clear();
                }
            }
            finally
            {
                // 長期鍵はここで作った複製なので、用が済んだら消す。
                CryptographicOperations.ZeroMemory(pairingKey);
            }

            Report(string.Format("HELLO を受信しました: {0} (接続 {1})", deviceId, key));
            await NotifyAuthAsync(CrkProtocol.Challenge(nonceServer), gattSession);
        }

        /// <summary>
        /// CONFIRM を検証し、通れば ACCEPT を返して Control を開放する。
        /// </summary>
        async Task HandleConfirmAsync(GattSession gattSession, byte[] data)
        {
            string key = SessionKeyOf(gattSession);

            ClientSession session;
            lock (_sessions)
            {
                _sessions.TryGetValue(key, out session);
            }

            if (session == null || session.SessionKey == null)
            {
                Report("HELLO を受けていない接続から CONFIRM が来ました。");
                await NotifyAuthAsync(CrkProtocol.AuthFail(CrkProtocol.AuthNoSession), gattSession);
                return;
            }

            if (IsBlocked(session))
            {
                await NotifyAuthAsync(CrkProtocol.AuthFail(CrkProtocol.AuthTooManyFailures), gattSession);
                return;
            }

            if (data.Length != CrkProtocol.ConfirmLength)
            {
                Report(string.Format("CONFIRM の長さが不正です ({0} バイト)。", data.Length));
                await RejectAsync(session, gattSession, CrkProtocol.AuthBadRequest);
                return;
            }

            var received = new byte[CrkProtocol.MacSize];
            Array.Copy(data, 1, received, 0, received.Length);

            byte[] serverMac;
            lock (session.Gate)
            {
                if (session.SessionKey == null)
                {
                    Report("検証の途中でセッションが失われました。");
                    return;
                }

                byte[] expected = CrkCrypto.ComputeConfirmMac(
                    session.SessionKey, "client", session.NonceClient, session.NonceServer);

                // 比較は必ず定数時間で行う。1 バイトずつ合わせ込まれないようにするため。
                if (!CrkCrypto.FixedTimeEquals(expected, received))
                    serverMac = null;
                else
                    serverMac = CrkCrypto.ComputeConfirmMac(
                        session.SessionKey, "server", session.NonceClient, session.NonceServer);

                if (serverMac != null)
                {
                    session.IsAuthenticated = true;
                    session.Failures = 0;
                }
            }

            if (serverMac == null)
            {
                Report("CONFIRM の検証に失敗しました。");
                await RejectAsync(session, gattSession, CrkProtocol.AuthMacMismatch);
                return;
            }

            Report(string.Format("セッションを確立しました: {0}", session.DeviceId));

            // MTU はラベルの長さを決める。小さいと黙って切り詰まるので必ず出す。
            int budget = CrkProtocol.LabelBudget(session.MaxPduSize);
            Report(string.Format("MTU={0} (ラベルに使えるのは {1} バイト){2}",
                session.MaxPduSize, Math.Max(budget, 0),
                session.MaxPduSize < CrkProtocol.PduForFullLabel
                    ? string.Format(" ※ {0} 未満です", CrkProtocol.PduForFullLabel)
                    : ""));
            await NotifyAuthAsync(CrkProtocol.Accept(serverMac), gattSession);
            SessionEstablished?.Invoke(this, session.DeviceId);
        }

        /// <summary>
        /// 失敗を数え、鍵を捨てて理由を返す。3 回続いたら 30 秒受け付けない。
        ///
        /// Windows には Peripheral 側から LE リンクを切る API が無いので、
        /// Goal.md の「数回失敗したら接続を切る」は受け付けの停止で代替している。
        /// </summary>
        async Task RejectAsync(ClientSession session, GattSession gattSession, byte reason)
        {
            int failures;
            lock (session.Gate)
            {
                session.ResetKeys();
                failures = ++session.Failures;
                if (failures >= CrkProtocol.MaxAuthFailures)
                    session.BlockedUntil = DateTime.UtcNow.AddSeconds(30);
            }

            if (failures >= CrkProtocol.MaxAuthFailures)
            {
                Report(string.Format("認証の失敗が {0} 回続いたため、30 秒間受け付けません。", failures));
                reason = CrkProtocol.AuthTooManyFailures;
            }

            await NotifyAuthAsync(CrkProtocol.AuthFail(reason), gattSession);
        }

        static bool IsBlocked(ClientSession session) =>
            session.BlockedUntil > DateTime.UtcNow;

        /// <summary>
        /// Control を受け付けてよい接続かどうか。HELLO/CONFIRM を通していない接続は false。
        /// </summary>
        bool TryGetAuthenticatedSession(GattSession gattSession, out ClientSession session)
        {
            lock (_sessions)
            {
                if (!_sessions.TryGetValue(SessionKeyOf(gattSession), out session)) return false;
            }
            return session.IsAuthenticated;
        }

        static string SessionKeyOf(GattSession gattSession)
        {
            // Session が取れないことは無いはずだが、取れなければ全員を同じ枠にまとめる。
            // まとめても認証を通さない限り何も通らないので、緩くなることはない。
            if (gattSession == null || gattSession.DeviceId == null) return "(unknown)";
            return gattSession.DeviceId.Id;
        }

        ClientSession GetOrCreateSession(string key, GattSession gattSession)
        {
            ClientSession session;
            lock (_sessions)
            {
                if (!_sessions.TryGetValue(key, out session))
                {
                    session = new ClientSession { Key = key };
                    _sessions[key] = session;
                }
            }

            // 切断されたらセッションを捨てる。捨てないと、同じアドレスを名乗る相手が
            // 認証済みの状態をそのまま引き継げてしまう。
            if (!session.Watched && gattSession != null)
            {
                session.Watched = true;
                gattSession.SessionStatusChanged += OnGattSessionStatusChanged;

                // MTU はスマホ側が接続直後に広げる。後から変わることもあるので追う。
                gattSession.MaxPduSizeChanged += OnMaxPduSizeChanged;
            }

            if (gattSession != null) session.MaxPduSize = gattSession.MaxPduSize;

            return session;
        }

        /// <summary>
        /// あるデバイスIDのセッションを打ち切る。設定からデバイスを削除したときに使う。
        ///
        /// これが無いと、削除したのに繋ぎっぱなしのスマホがそのまま操作を続けられる。
        /// 認証は接続時に一度だけなので、削除の効果は次の接続まで出ない。
        /// </summary>
        public void RevokeSessions(Guid deviceId)
        {
            int revoked = 0;
            lock (_sessions)
            {
                foreach (var session in _sessions.Values)
                {
                    if (session.DeviceId != deviceId) continue;
                    lock (session.Gate) session.ResetKeys();
                    revoked++;
                }
            }

            if (revoked > 0)
                Report(string.Format("削除されたデバイスのセッションを {0} 件打ち切りました。", revoked));
        }

        void OnMaxPduSizeChanged(GattSession sender, object args)
        {
            ClientSession session;
            lock (_sessions)
            {
                if (!_sessions.TryGetValue(SessionKeyOf(sender), out session)) return;
            }

            session.MaxPduSize = sender.MaxPduSize;
            Report(string.Format("MTU が変わりました: {0}", session.MaxPduSize));
        }

        void OnGattSessionStatusChanged(GattSession sender, GattSessionStatusChangedEventArgs args)
        {
            if (args.Status != GattSessionStatus.Closed) return;

            string key = SessionKeyOf(sender);

            // 組み立て中のペアリングの断片を、切れた接続のぶんだけ捨てる
            lock (_pairingGate)
            {
                if (_uploadOwner == key)
                {
                    _upload.Clear();
                    _uploadOwner = null;
                }
            }

            ClientSession session;
            lock (_sessions)
            {
                if (!_sessions.TryGetValue(key, out session)) return;
                _sessions.Remove(key);
            }

            lock (session.Gate) session.ResetKeys();
            sender.SessionStatusChanged -= OnGattSessionStatusChanged;
            sender.MaxPduSizeChanged -= OnMaxPduSizeChanged;
            Report("接続が切れたのでセッションを破棄しました。");
        }

        // ------------------------------------------------------------------
        // ペアリング v5: 鍵の束を分割して運ぶ (PairingTransfer 参照)
        //
        // ペアリング画面を開いていないときの要求は受け付けない。
        // 総当たりでペアリングを仕掛けられないようにするための線引き。
        // 応答は必ず要求してきた接続にだけ返す。複数の手順に分かれたので、
        // 宛先を絞らないと別の接続の待ち受けに断片が紛れ込む。
        // ------------------------------------------------------------------

        /// <summary>PAIR_KEY_READ に PC の鍵の束の断片で答える。</summary>
        async Task HandlePairKeyReadAsync(GattSession gattSession, byte[] data)
        {
            byte[] bundle;
            lock (_pairingGate) bundle = _pairingKeyBundle;

            if (bundle == null)
            {
                Report("ペアリング画面が開いていないため、鍵の要求を拒否しました。");
                await NotifyAuthAsync(CrkProtocol.PairResponse(CrkProtocol.PairNotPairing), gattSession);
                return;
            }

            byte[] chunk = PairingTransfer.TryParseKeyRead(data, out int offset)
                ? PairingTransfer.BuildKeyChunk(bundle, offset, PairingTransfer.ChunkCapacity(MaxPduOf(gattSession)))
                : null;

            if (chunk == null)
            {
                Report(string.Format("鍵の要求が不正です ({0} バイト)。", data.Length));
                await NotifyAuthAsync(CrkProtocol.PairResponse(CrkProtocol.PairBadRequest), gattSession);
                return;
            }

            if (offset == 0) Report("スマホが PC の鍵を読み始めました。");
            await NotifyAuthAsync(chunk, gattSession);
        }

        /// <summary>
        /// PAIR_UPLOAD を受け取る。途中なら ACK、揃ったら鍵を導出して PAIR_RESPONSE を返す。
        /// </summary>
        async Task HandlePairUploadAsync(GattSession gattSession, byte[] data)
        {
            string key = SessionKeyOf(gattSession);

            // 切断の検知 (途中経過の破棄) のために監視を付けておく。
            // 作るのは未認証のセッション枠なので、これで何かが通るようになることはない。
            GetOrCreateSession(key, gattSession);

            Func<byte[], string, PairingResult> handler;
            PairingUploadAssembler.Result result;
            byte[] completed = null;
            int next = 0;

            lock (_pairingGate)
            {
                handler = _pairingHandler;
                if (handler == null)
                {
                    result = PairingUploadAssembler.Result.Rejected;
                }
                else if (!PairingTransfer.TryParseUpload(data, out int offset, out int total, out byte[] chunk))
                {
                    _upload.Clear();
                    _uploadOwner = null;
                    result = PairingUploadAssembler.Result.Rejected;
                }
                else if (offset != 0 && _uploadOwner != key)
                {
                    // 別の接続が組み立て中の束の続きを送ってきた。続きは受け付けない。
                    // (offset 0 なら誰からでも始め直せる。ペアリング画面を開いている間だけの話なので許容している)
                    result = PairingUploadAssembler.Result.Rejected;
                }
                else
                {
                    if (offset == 0) _uploadOwner = key;
                    result = _upload.Accept(offset, total, chunk);
                    next = _upload.Received;

                    if (result == PairingUploadAssembler.Result.Complete)
                        completed = _upload.Completed;
                    if (result != PairingUploadAssembler.Result.Partial)
                        _uploadOwner = null;
                }
            }

            if (handler == null)
            {
                Report("ペアリング画面が開いていないため、ペアリング要求を拒否しました。");
                await NotifyAuthAsync(CrkProtocol.PairResponse(CrkProtocol.PairNotPairing), gattSession);
                return;
            }

            if (result == PairingUploadAssembler.Result.Rejected)
            {
                Report(string.Format("スマホの鍵の断片が不正なので破棄しました ({0} バイト)。", data.Length));
                await NotifyAuthAsync(CrkProtocol.PairResponse(CrkProtocol.PairBadRequest), gattSession);
                return;
            }

            if (result == PairingUploadAssembler.Result.Partial)
            {
                await NotifyAuthAsync(PairingTransfer.BuildUploadAck(next), gattSession);
                return;
            }

            byte[] phoneKeyBundle = completed.AsSpan(0, CrkCrypto.PhoneKeyBundleSize).ToArray();
            string deviceName = PairingTransfer.ExtractDeviceName(completed);
            Report(string.Format("ペアリング要求を受信しました。端末名: {0}", deviceName ?? "(なし)"));

            PairingResult pairing;
            try
            {
                pairing = handler(phoneKeyBundle, deviceName);
            }
            catch (Exception ex)
            {
                Report("ペアリングの処理で例外: " + ex.Message);
                pairing = PairingResult.Reject(CrkProtocol.PairBadRequest);
            }

            await NotifyAuthAsync(pairing.Status == CrkProtocol.PairOk
                ? CrkProtocol.PairResponse(pairing.Status, pairing.DeviceId)
                : CrkProtocol.PairResponse(pairing.Status), gattSession);
        }

        static int MaxPduOf(GattSession gattSession)
        {
            try
            {
                return gattSession?.MaxPduSize ?? 23;
            }
            catch (Exception)
            {
                // 切断直後などで取れなければ、どの接続でも通る最小値に合わせる
                return 23;
            }
        }

        /// <summary>
        /// Auth の通知を出す。<paramref name="target"/> を渡すとその接続にだけ送る。
        /// セッション確立のやり取りは相手ごとに違うので、必ず宛先を指定すること。
        /// </summary>
        public async Task NotifyAuthAsync(byte[] payload, GattSession target = null)
        {
            if (!IsRunning || _auth == null) return;

            try
            {
                var client = target == null ? null : FindSubscribedClient(target);
                if (client != null)
                    await _auth.NotifyValueAsync(ToBuffer(payload), client);
                else
                    await _auth.NotifyValueAsync(ToBuffer(payload));
            }
            catch (Exception ex)
            {
                Report("Auth の通知に失敗: " + ex.Message);
            }
        }

        GattSubscribedClient FindSubscribedClient(GattSession target)
        {
            string key = SessionKeyOf(target);
            foreach (var client in _auth.SubscribedClients)
            {
                if (SessionKeyOf(client.Session) == key) return client;
            }
            return null;
        }

        async void OnControlWriteRequested(GattLocalCharacteristic sender, GattWriteRequestedEventArgs args)
        {
            // await をまたぐ前に取り出す。
            var gattSession = args.Session;

            var deferral = args.GetDeferral();

            // **ここは await より前でなければならない。** 鎖に固定できるのは
            // 「WriteRequested が上がってきた順」で、それが分かるのはここまで。
            // 一度でも await を挟むと、その先の再開順はもう保証されない。
            // (上がってきた順そのものが正しいとは限らない。それは並べ替えで直す)
            var ticket = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var waitTurn = EnqueueControl(gattSession, ticket.Task);

            try
            {
                var request = await args.GetRequestAsync();

                var data = ToBytes(request.Value);

                if (request.Option == GattWriteOption.WriteWithResponse)
                    request.Respond();

                // 自分の番が来るまで待つ。カウンタを触るのはこの後だけ。
                await waitTurn;

                // Phase 5c: セッション確立を通していない接続からの書き込みは捨てる。
                // 線の上には何も返さない (相手にヒントを与えない)。ログには残す。
                ClientSession session;
                if (!TryGetAuthenticatedSession(gattSession, out session))
                {
                    Report("未認証の接続からの Control を破棄しました。");
                    return;
                }

                // Phase 5d: ここから先は暗号化されている。
                ulong counter;
                data = OpenControl(session, data, out counter);
                if (data == null) return;

                // ここで直接流さない。**上がってきた順は既に狂っていることがある**ので、
                // フレームに載っているカウンタの順に並べ直してから流す
                // (Goal.md「Control の入れ替わりはどこで起きるか」)。
                DeliverInOrder(session, counter, data);
            }
            catch (Exception ex)
            {
                Report("Control の処理で例外: " + ex.Message);
            }
            finally
            {
                // **例外で抜けても必ず次を通す。** ここを漏らすと、その接続の
                // Control が以後すべて止まる。
                ticket.TrySetResult(true);
                deferral.Complete();
            }
        }

        /// <summary>
        /// 並べ替えを通った Control を実際に流す。
        /// **鎖の順番を持っている間にだけ呼ぶこと** (<see cref="ClientSession.ControlChain"/>)。
        /// </summary>
        void DispatchControl(ClientSession session, byte[] data)
        {
            if (!CrkProtocol.IsValidControl(data))
            {
                Report("Control の長さ、opcode、番号または値が不正です。");
                return;
            }

            // Phase 6d: 「誰が送ってきたか」をイベントに載せる。認証を通っている
            // 以上ここは必ず埋まっている (HELLO で名乗った ID)。
            var from = session.DeviceId;

            switch (data[0])
            {
                case CrkProtocol.OpButton:
                    ButtonEvent?.Invoke(this, new ButtonEventArgs(from, data[1], data[2], data[3] == 1));
                    break;
                case CrkProtocol.OpProfile:
                    ProfileChangeRequested?.Invoke(this, new ProfileChangeEventArgs(from, data[1]));
                    break;
                case CrkProtocol.OpAnalog:
                    SliderEvent?.Invoke(this, SliderEventArgs.Absolute(from, data[1], data[2], data[3]));
                    break;
                case CrkProtocol.OpAnalogDelta:
                    // int8 として読む。2 の補数のまま送られてくる。
                    SliderEvent?.Invoke(this, SliderEventArgs.Delta(from, data[1], data[2], unchecked((sbyte)data[3])));
                    break;
                case CrkProtocol.OpRequestLayout:
                    Report(string.Format("レイアウトの再送要求を受けました: {0}", from));
                    LayoutRequested?.Invoke(this, from);
                    break;
                default:
                    Report(string.Format("未対応の opcode: 0x{0:X2}", data[0]));
                    break;
            }
        }

        /// <summary>
        /// この接続の処理待ちの列に自分を繋ぎ、**一つ前が終わるのを待つ Task** を返す。
        /// セッションがまだ無い接続 (認証前) は順番を気にする必要が無いので素通しする。
        /// </summary>
        Task EnqueueControl(GattSession gattSession, Task mine)
        {
            ClientSession session;
            lock (_sessions)
            {
                if (!_sessions.TryGetValue(SessionKeyOf(gattSession), out session))
                    return Task.CompletedTask;
            }

            return EnqueueOnChain(session, mine);
        }

        /// <summary>
        /// <see cref="EnqueueControl"/> の中身。並べ替えの期限も同じ列に並ぶので、
        /// ハンドラと期限が同時に列を触ることはない。
        /// </summary>
        static Task EnqueueOnChain(ClientSession session, Task mine)
        {
            lock (session.ChainGate)
            {
                var previous = session.ControlChain;
                session.ControlChain = mine;
                return previous;
            }
        }

        /// <summary>
        /// Control のフレームを開き、リプレイを弾く。駄目なら null。
        /// 開けたときは <paramref name="counter"/> に並べ替え用の番号が入る。
        /// </summary>
        byte[] OpenControl(ClientSession session, byte[] frame, out ulong counter)
        {
            byte[] plaintext;
            counter = 0;

            lock (session.Gate)
            {
                if (session.SessionKey == null)
                {
                    Report("セッション鍵が無いので Control を破棄しました。");
                    return null;
                }

                if (!CrkCrypto.TryOpen(session.SessionKey, CrkCrypto.DirectionControl,
                                       frame, out plaintext, out counter))
                {
                    Report("Control を復号できませんでした。破棄します。");
                    return null;
                }

                if (!session.AcceptCounter(counter))
                {
                    Report(string.Format(
                        "リプレイの Control を破棄しました (counter={0}, 最新={1})。",
                        counter, session.HighestReceivedCounter));
                    return null;
                }
            }

            return plaintext;
        }

        /// <summary>
        /// カウンタの順に並べ直してから <see cref="DispatchControl"/> へ流す。
        /// 呼ぶのは鎖の順番を持っている間だけ。
        /// </summary>
        void DeliverInOrder(ClientSession session, ulong counter, byte[] plaintext)
        {
            var ready = new List<byte[]>();
            ulong lost = 0;
            bool armDeadline = false;

            lock (session.Gate)
            {
                // 最初の 1 本が基準。番号がいくつから始まっても構わない。
                if (!session.Enqueue(counter, plaintext, ready, ReorderCapacity, out lost))
                {
                    Report(string.Format("並べ替えに間に合わなかった Control を破棄しました (counter={0}, 期待={1})。",
                        counter, session.NextExpected));
                    return;
                }

                if (session.Pending.Count > 0 && !session.GapDeadlineArmed)
                {
                    session.GapDeadlineArmed = true;
                    armDeadline = true;
                }
            }

            if (lost > 0)
                Report(string.Format("Control が溜まりすぎたので {0} 本飛ばしました。", lost));

            foreach (var frame in ready) DispatchControl(session, frame);

            if (armDeadline) ArmGapDeadline(session);
        }

        /// <summary>
        /// 穴が埋まらないまま期限が来たら、待つのをやめて先へ進む。
        ///
        /// **これが無いと、フレームが 1 本落ちただけでその接続が永久に止まる。**
        /// 直そうとしている症状 (2400 本に 1 回の取りこぼし) より遥かに重いので、
        /// 期限は必須。
        ///
        /// 鎖に並んでから列を触るので、その間に穴が埋まっていれば何も飛ばさない。
        /// </summary>
        async void ArmGapDeadline(ClientSession session)
        {
            await Task.Delay(ReorderDeadline);

            var ticket = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var waitTurn = EnqueueOnChain(session, ticket.Task);

            try
            {
                await waitTurn;

                var ready = new List<byte[]>();
                ulong lost = 0;
                bool again = false;

                lock (session.Gate)
                {
                    session.GapDeadlineArmed = false;

                    // 待っている間に埋まったかもしれない。まずはそれを流す。
                    session.DrainPending(ready);
                    if (session.Pending.Count > 0) lost = session.SkipGap(ready);

                    if (session.Pending.Count > 0)
                    {
                        session.GapDeadlineArmed = true;
                        again = true;
                    }
                }

                if (lost > 0)
                    Report(string.Format("Control が {0} 本届かないので飛ばしました。", lost));

                foreach (var frame in ready) DispatchControl(session, frame);

                if (again) ArmGapDeadline(session);
            }
            catch (Exception ex)
            {
                Report("並べ替えの期限処理で例外: " + ex.Message);
            }
            finally
            {
                ticket.TrySetResult(true);
            }
        }

        /// <summary>
        /// State を通知する。認証済みの接続にだけ、その接続の鍵で暗号化して送る。
        /// 未認証の相手には何も送らない。
        ///
        /// Phase 6d: **宛先は必須**。<paramref name="target"/> と名乗った ID が
        /// 一致する接続にだけ送る。全員宛は用意していない。用意すると
        /// 呼び出し側を読んだだけでは「どちらのつもりか」が分からなくなり、
        /// 6c で起きた「無関係なスマホに他人の配置が届く」を繰り返すため。
        ///
        /// 相手が繋がっていなければ何も起きない (それで正しい。次に繋いだときに
        /// レイアウトの再送要求が来る)。
        /// </summary>
        public async Task NotifyStateAsync(byte[] payload, Guid target)
        {
            if (!IsRunning || _state == null) return;

            foreach (var client in _state.SubscribedClients)
            {
                ClientSession session;
                if (!TryGetAuthenticatedSession(client.Session, out session)) continue;
                if (session.DeviceId != target) continue;

                byte[] frame;
                lock (session.Gate)
                {
                    if (session.SessionKey == null) continue;

                    // ここまで来ることはまずないが、カウンタを一周させると
                    // nonce が再利用されて鍵が破れる。回るくらいなら送らない。
                    if (session.SendCounter == ulong.MaxValue)
                    {
                        Report("State のカウンタが上限に達しました。繋ぎ直してください。");
                        continue;
                    }

                    frame = CrkCrypto.Seal(session.SessionKey, CrkCrypto.DirectionState,
                                           ++session.SendCounter, payload);
                }

                try
                {
                    await _state.NotifyValueAsync(ToBuffer(frame), client);
                }
                catch (Exception ex)
                {
                    Report("State の通知に失敗: " + ex.Message);
                }
            }
        }

        public void Stop()
        {
            if (!IsRunning) return;

            _aliveTimer?.Dispose();
            _aliveTimer = null;

            try
            {
                _provider.StopAdvertising();
            }
            catch (Exception ex)
            {
                Report("アドバタイズの停止で例外: " + ex.Message);
            }
            finally
            {
                lock (_sessions)
                {
                    foreach (var session in _sessions.Values)
                    {
                        lock (session.Gate) session.ResetKeys();
                    }
                    _sessions.Clear();
                }

                _provider = null;
                _state = null;
                _auth = null;
                _pairingHandler = null;
                IsRunning = false;
            }
        }

        static byte[] ToBytes(IBuffer buffer)
        {
            var bytes = new byte[buffer.Length];
            DataReader.FromBuffer(buffer).ReadBytes(bytes);
            return bytes;
        }

        static IBuffer ToBuffer(byte[] bytes)
        {
            var writer = new DataWriter();
            writer.WriteBytes(bytes);
            return writer.DetachBuffer();
        }
    }
}
