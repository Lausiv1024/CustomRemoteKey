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
    /// BLE の Peripheral (GATT サーバ)。スマホ (Central) からの接続を受ける。
    ///
    /// Phase 2a/2b のスパイクで検証した内容を本体に移植したもの。
    /// 認証・暗号化はまだ無い (Phase 5 で入れる)。
    /// </summary>
    internal sealed class BlePeripheral
    {
        GattServiceProvider _provider;
        GattLocalCharacteristic _state;

        public event EventHandler<ButtonEventArgs> ButtonEvent;
        public event EventHandler<int> ProfileChangeRequested;
        public event EventHandler<string> Log;

        /// <summary>
        /// スマホが State の通知を購読したとき。
        /// ここでレイアウト (ボタン名など) を一括送信する。
        /// </summary>
        public event EventHandler ClientSubscribed;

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
            //TODO Phase 5: Auth でアプリ層のペアリング / セッション確立を行う。
            //              それまでは受け取った内容をログに出すだけ。
            var auth = await AddCharacteristicAsync(CrkProtocol.AuthUuid, "Auth",
                new GattLocalCharacteristicParameters
                {
                    CharacteristicProperties = GattCharacteristicProperties.Write | GattCharacteristicProperties.Notify,
                    WriteProtectionLevel = GattProtectionLevel.Plain,
                    ReadProtectionLevel = GattProtectionLevel.Plain,
                    UserDescription = "Auth",
                });
            auth.WriteRequested += OnAuthWriteRequested;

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

            await AddCharacteristicAsync(CrkProtocol.InfoUuid, "Info",
                new GattLocalCharacteristicParameters
                {
                    CharacteristicProperties = GattCharacteristicProperties.Read,
                    ReadProtectionLevel = GattProtectionLevel.Plain,
                    UserDescription = "Info",
                    StaticValue = ToBuffer(infoPayload),
                });
        }

        async Task<GattLocalCharacteristic> AddCharacteristicAsync(
            Guid uuid, string name, GattLocalCharacteristicParameters parameters)
        {
            var result = await _provider.Service.CreateCharacteristicAsync(uuid, parameters);
            if (result.Error != BluetoothError.Success)
                throw new InvalidOperationException(string.Format("{0} ({1}): {2}", name, uuid, result.Error));
            return result.Characteristic;
        }

        async void OnAuthWriteRequested(GattLocalCharacteristic sender, GattWriteRequestedEventArgs args)
        {
            var deferral = args.GetDeferral();
            try
            {
                var request = await args.GetRequestAsync();
                var data = ToBytes(request.Value);
                Report(string.Format("Auth 受信: {0} バイト", data.Length));

                if (request.Option == GattWriteOption.WriteWithResponse)
                    request.Respond();
            }
            catch (Exception ex)
            {
                Report("Auth の処理で例外: " + ex.Message);
            }
            finally
            {
                deferral.Complete();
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
