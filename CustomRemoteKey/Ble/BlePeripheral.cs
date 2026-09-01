using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

namespace CustomRemoteKey.Ble
{
    internal sealed class ButtonEventArgs : EventArgs
    {
        public int Profile { get; }
        public int ButtonId { get; }
        public bool Pressed { get; }

        public ButtonEventArgs(int profile, int buttonId, bool pressed)
        {
            Profile = profile;
            ButtonId = buttonId;
            Pressed = pressed;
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

    /// <summary>
    /// BLE の Peripheral (GATT サーバ)。スマホ (Central) からの接続を受ける。
    ///
    /// Phase 2a/2b のスパイクで検証した内容を本体に移植したもの。
    /// Auth では Phase 5b のペアリングを扱う。
    /// セッション確立 (5c) と Control/State の暗号化 (5d) はまだ。
    /// </summary>
    internal sealed class BlePeripheral
    {
        GattServiceProvider _provider;
        GattLocalCharacteristic _state;
        GattLocalCharacteristic _auth;
        byte[] _infoPayload;

        /// <summary>
        /// ペアリング画面が開いている間だけ設定される。受け取ったスマホの公開鍵を渡し、
        /// 戻り値をそのまま PAIR_RESPONSE の status として返す。
        /// null のときはペアリング要求を拒否する。
        /// </summary>
        Func<byte[], string, PairingResult> _pairingHandler;

        /// <summary>この PC の BLE アドレス。ペアリング QR に載せる。</summary>
        public ulong BluetoothAddress { get; private set; }

        public bool IsPairing => _pairingHandler != null;

        public event EventHandler<ButtonEventArgs> ButtonEvent;
        public event EventHandler<int> ProfileChangeRequested;
        public event EventHandler<string> Log;

        /// <summary>
        /// スマホが State の通知を購読したとき。
        /// ただし Windows はスマホの異常終了を検知できず、再購読でも発火しないことが
        /// あるため、これだけに頼ってはいけない。確実なのは <see cref="LayoutRequested"/>。
        /// </summary>
        public event EventHandler ClientSubscribed;

        /// <summary>
        /// スマホからレイアウトの再送を要求されたとき。接続確立ごとに必ず来る。
        /// </summary>
        public event EventHandler LayoutRequested;

        public bool IsRunning { get; private set; }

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
            Report("BLE サーバを開始しました。");
            return true;
        }

        async Task CreateCharacteristicsAsync(byte[] infoPayload)
        {
            //TODO Phase 5c: セッション確立 (HELLO / CHALLENGE / CONFIRM / ACCEPT) を
            //               ここに足す。現状はペアリング要求だけを扱う。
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
                int count = sender.SubscribedClients.Count;
                Report(string.Format("購読クライアント数: {0}", count));
                if (count > 0)
                    ClientSubscribed?.Invoke(this, EventArgs.Empty);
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
        /// ペアリングの受け入れを開始する。ペアリング画面が開いている間だけ有効。
        /// ハンドラは (スマホの公開鍵, スマホが名乗った端末名) を受け取り、
        /// 受理するかどうかと採番したデバイスIDを返す。
        /// </summary>
        public void BeginPairing(Func<byte[], string, PairingResult> handler)
        {
            _pairingHandler = handler;
            Report("ペアリングの受け入れを開始しました。");
        }

        public void EndPairing()
        {
            if (_pairingHandler == null) return;
            _pairingHandler = null;
            Report("ペアリングの受け入れを終了しました。");
        }

        async void OnAuthWriteRequested(GattLocalCharacteristic sender, GattWriteRequestedEventArgs args)
        {
            byte[] data = null;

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
                    case CrkProtocol.OpPairRequest:
                        await HandlePairRequestAsync(data);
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

        async Task HandlePairRequestAsync(byte[] data)
        {
            var handler = _pairingHandler;
            if (handler == null)
            {
                // ペアリング画面を開いていないときの要求は受け付けない。
                // 総当たりでペアリングを仕掛けられないようにするための線引き。
                Report("ペアリング画面が開いていないため、ペアリング要求を拒否しました。");
                await NotifyAuthAsync(CrkProtocol.PairResponse(CrkProtocol.PairNotPairing));
                return;
            }

            if (data.Length < CrkProtocol.PairRequestMinLength)
            {
                Report(string.Format("ペアリング要求が短すぎます ({0} バイト)。", data.Length));
                await NotifyAuthAsync(CrkProtocol.PairResponse(CrkProtocol.PairBadRequest));
                return;
            }

            var publicKey = new byte[CrkProtocol.PublicKeySize];
            Array.Copy(data, 1, publicKey, 0, publicKey.Length);

            int nameLength = data.Length - CrkProtocol.PairRequestMinLength;
            string deviceName = nameLength > 0
                ? System.Text.Encoding.UTF8.GetString(data, CrkProtocol.PairRequestMinLength, nameLength)
                : null;

            Report(string.Format("ペアリング要求を受信しました。端末名: {0}", deviceName ?? "(なし)"));

            PairingResult result;
            try
            {
                result = handler(publicKey, deviceName);
            }
            catch (Exception ex)
            {
                Report("ペアリングの処理で例外: " + ex.Message);
                result = PairingResult.Reject(CrkProtocol.PairBadRequest);
            }

            await NotifyAuthAsync(result.Status == CrkProtocol.PairOk
                ? CrkProtocol.PairResponse(result.Status, result.DeviceId)
                : CrkProtocol.PairResponse(result.Status));
        }

        public async Task NotifyAuthAsync(byte[] payload)
        {
            if (!IsRunning || _auth == null) return;

            try
            {
                await _auth.NotifyValueAsync(ToBuffer(payload));
            }
            catch (Exception ex)
            {
                Report("Auth の通知に失敗: " + ex.Message);
            }
        }

        async void OnControlWriteRequested(GattLocalCharacteristic sender, GattWriteRequestedEventArgs args)
        {
            var deferral = args.GetDeferral();
            try
            {
                var request = await args.GetRequestAsync();
                var data = ToBytes(request.Value);

                if (request.Option == GattWriteOption.WriteWithResponse)
                    request.Respond();

                if (data.Length < 4)
                {
                    Report("Control のフォーマットが不正 (4 バイト未満)。");
                    return;
                }

                switch (data[0])
                {
                    case CrkProtocol.OpButton:
                        ButtonEvent?.Invoke(this, new ButtonEventArgs(data[1], data[2], data[3] == 1));
                        break;
                    case CrkProtocol.OpProfile:
                        ProfileChangeRequested?.Invoke(this, data[1]);
                        break;
                    case CrkProtocol.OpRequestLayout:
                        Report("レイアウトの再送要求を受けました。");
                        LayoutRequested?.Invoke(this, EventArgs.Empty);
                        break;
                    default:
                        Report(string.Format("未対応の opcode: 0x{0:X2}", data[0]));
                        break;
                }
            }
            catch (Exception ex)
            {
                Report("Control の処理で例外: " + ex.Message);
            }
            finally
            {
                deferral.Complete();
            }
        }

        public async Task NotifyStateAsync(byte[] payload)
        {
            if (!IsRunning || _state == null) return;
            if (_state.SubscribedClients.Count == 0) return;

            try
            {
                await _state.NotifyValueAsync(ToBuffer(payload));
            }
            catch (Exception ex)
            {
                Report("State の通知に失敗: " + ex.Message);
            }
        }

        public void Stop()
        {
            if (!IsRunning) return;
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
