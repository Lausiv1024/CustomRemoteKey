using System.Text;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

namespace BleServerSpike;

/// <summary>
/// Phase 2a の疎通スパイク。捨てて良いコード。
///
/// 目的は Goal.md で唯一未検証の前提を潰すこと:
///   「Windows が GattServiceProvider で Peripheral (GATT サーバ) になれるか」
///
/// 認証なし・平文・Protection Level は全て Plain。OS のペアリングは要求しない。
/// 検証手順は同ディレクトリの README.md を参照。
/// </summary>
internal static class Program
{
    // Goal.md で採番した UUID
    static readonly Guid ServiceUuid = new("074a67bf-6c46-4d99-b802-6f5e15bceaba");
    static readonly Guid AuthUuid = new("0985bbbe-c3de-4951-af0f-15fb45a83fc4");
    static readonly Guid ControlUuid = new("abd9d14b-2cd2-40d6-b6b0-aab888f87564");
    static readonly Guid StateUuid = new("efb7067d-ae62-4585-a95d-4df358b5510a");
    static readonly Guid InfoUuid = new("49f804bc-a591-4948-b0c5-803fa120a807");

    const int ProfileCount = 6;
    const byte DefaultCols = 4;
    const byte DefaultRows = 5;

    static GattLocalCharacteristic _state;
    static int _notifyCounter;

    static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine("=== CustomRemoteKey BLE GATT サーバ疎通スパイク (Phase 2a) ===");
        Console.WriteLine();

        // --seconds N を付けると N 秒だけ動かして自動終了する (ログ採取用)
        int autoExitSeconds = 0;
        int secondsIndex = Array.IndexOf(args, "--seconds");
        if (secondsIndex >= 0 && secondsIndex + 1 < args.Length)
            int.TryParse(args[secondsIndex + 1], out autoExitSeconds);

        if (!await PrintAdapterInfoAsync())
            return 1;

        // GattServiceProvider 固有の問題か、アダプタ全般の問題かを切り分ける。
        // BluetoothLEAdvertisementPublisher は GATT を伴わない最も単純なアドバタイズ API。
        if (args.Contains("--publisher"))
        {
            await RunPublisherOnlyTestAsync();
            return 0;
        }

        var createResult = await GattServiceProvider.CreateAsync(ServiceUuid);
        if (createResult.Error != BluetoothError.Success)
        {
            Console.WriteLine($"[NG] サービスの作成に失敗: {createResult.Error}");
            return 1;
        }

        var provider = createResult.ServiceProvider;
        Console.WriteLine($"サービス作成: {ServiceUuid}");

        try
        {
            await CreateCharacteristicsAsync(provider);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[NG] Characteristic の作成に失敗: {ex.Message}");
            return 1;
        }

        provider.AdvertisementStatusChanged += (sender, args) =>
            Console.WriteLine($"[アドバタイズ] 状態={sender.AdvertisementStatus} エラー={args.Error}");

        if (args.Contains("--matrix"))
        {
            await RunAdvertisingMatrixAsync(provider);
            return 0;
        }

        // IsDiscoverable=true にすると、31バイトのアドバタイズ枠に
        // フラグ(3) + 128bit UUID(18) + デバイス名 が収まらず Aborted になることがある。
        // 既定では名前を載せない。--discoverable で切り替えられる。
        bool discoverable = args.Contains("--discoverable");
        try
        {
            provider.StartAdvertising(new GattServiceProviderAdvertisingParameters
            {
                IsConnectable = true,
                IsDiscoverable = discoverable,
            });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[NG] アドバタイズの開始に失敗: {ex.Message}");
            Console.WriteLine("     アダプタが Peripheral ロールに対応していない可能性が高い。");
            return 1;
        }

        Console.WriteLine();
        Console.WriteLine("アドバタイズを開始しました。スマホの BLE スキャナから接続してください。");
        Console.WriteLine("※ アドバタイズされる名前は Windows の Bluetooth デバイス名になります");
        Console.WriteLine("   (GattServiceProvider では任意のローカル名を指定できないため)。");
        Console.WriteLine();
        Console.WriteLine("  n : State へテスト通知を送る   q / Enter : 終了");
        Console.WriteLine(new string('-', 70));

        await RunConsoleLoopAsync(provider, autoExitSeconds);

        Console.WriteLine($"終了直前のアドバタイズ状態: {provider.AdvertisementStatus}");
        provider.StopAdvertising();
        Console.WriteLine("アドバタイズを停止しました。");
        return 0;
    }

    /// <summary>このスパイクで一番知りたい情報。Peripheral ロールに対応しているか。</summary>
    static async Task<bool> PrintAdapterInfoAsync()
    {
        var adapter = await BluetoothAdapter.GetDefaultAsync();
        if (adapter is null)
        {
            Console.WriteLine("[NG] Bluetooth アダプタが見つかりません。");
            return false;
        }

        Console.WriteLine($"アダプタ アドレス        : {adapter.BluetoothAddress:X12}");
        Console.WriteLine($"  LowEnergySupported     : {adapter.IsLowEnergySupported}");
        Console.WriteLine($"  CentralRoleSupported   : {adapter.IsCentralRoleSupported}");
        Console.WriteLine($"  PeripheralRoleSupported: {adapter.IsPeripheralRoleSupported}   <-- 最重要");

        // 無線が切れているとアドバタイズは Aborted になる
        try
        {
            var radio = await adapter.GetRadioAsync();
            Console.WriteLine($"  Radio                  : {radio?.Name} / State={radio?.State}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  Radio                  : 取得失敗 ({ex.Message})");
        }
        Console.WriteLine();

        if (!adapter.IsLowEnergySupported)
        {
            Console.WriteLine("[NG] このアダプタは BLE に対応していません。");
            return false;
        }

        if (!adapter.IsPeripheralRoleSupported)
        {
            Console.WriteLine("[NG] このアダプタは Peripheral ロールに対応していません。");
            Console.WriteLine("     Goal.md の「PC = Peripheral」という前提が崩れます。");
            Console.WriteLine("     別の Bluetooth アダプタで再確認するか、GATT ロールの向きを再検討してください。");
            Console.WriteLine("     (一応このまま続行して、実際に失敗するかを見ます)");
            Console.WriteLine();
        }

        return true;
    }

    static async Task CreateCharacteristicsAsync(GattServiceProvider provider, bool verbose = true)
    {
        // Auth: ペアリング / セッション確立に使う。Phase 2a では中身を見るだけ。
        var auth = await AddCharacteristicAsync(provider, verbose, AuthUuid, "Auth", new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Write | GattCharacteristicProperties.Notify,
            WriteProtectionLevel = GattProtectionLevel.Plain,
            ReadProtectionLevel = GattProtectionLevel.Plain,
            UserDescription = "Auth",
        });
        auth.WriteRequested += OnAuthWriteRequested;

        // Control: ボタン入力。ACK を待たない WriteWithoutResponse が本命。
        // 汎用スキャナからは Write (WithResponse) で試せた方が楽なので両方許可する。
        var control = await AddCharacteristicAsync(provider, verbose, ControlUuid, "Control", new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.WriteWithoutResponse | GattCharacteristicProperties.Write,
            WriteProtectionLevel = GattProtectionLevel.Plain,
            UserDescription = "Control",
        });
        control.WriteRequested += OnControlWriteRequested;

        // State: PC -> スマホ の同期通知。
        _state = await AddCharacteristicAsync(provider, verbose, StateUuid, "State", new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Notify,
            ReadProtectionLevel = GattProtectionLevel.Plain,
            UserDescription = "State",
        });
        _state.SubscribedClientsChanged += (sender, args) =>
            Console.WriteLine($"[State] 購読クライアント数: {sender.SubscribedClients.Count}");

        // Info: プロトコルバージョンと各プロファイルのグリッドサイズ。静的な値で返す。
        await AddCharacteristicAsync(provider, verbose, InfoUuid, "Info", new GattLocalCharacteristicParameters
        {
            CharacteristicProperties = GattCharacteristicProperties.Read,
            ReadProtectionLevel = GattProtectionLevel.Plain,
            UserDescription = "Info",
            StaticValue = ToBuffer(BuildInfoPayload()),
        });
    }

    static async Task<GattLocalCharacteristic> AddCharacteristicAsync(
        GattServiceProvider provider, bool verbose, Guid uuid, string name, GattLocalCharacteristicParameters parameters)
    {
        var result = await provider.Service.CreateCharacteristicAsync(uuid, parameters);
        if (result.Error != BluetoothError.Success)
            throw new InvalidOperationException($"{name} ({uuid}): {result.Error}");

        if (verbose)
            Console.WriteLine($"  Characteristic 作成: {name,-8} {uuid}");
        return result.Characteristic;
    }

    /// <summary>
    /// Info のペイロード。Goal.md の「各プロファイルのグリッドサイズを返す」に対応。
    ///   [0]      プロトコルバージョン
    ///   [1]      プロファイル数
    ///   [2..]    プロファイルごとに (cols, rows)
    ///   [残り]   PC 名 (UTF-8)
    /// </summary>
    static byte[] BuildInfoPayload()
    {
        var payload = new List<byte> { 1, ProfileCount };
        for (int i = 0; i < ProfileCount; i++)
        {
            payload.Add(DefaultCols);
            payload.Add(DefaultRows);
        }
        payload.AddRange(Encoding.UTF8.GetBytes(Environment.MachineName));
        return payload.ToArray();
    }

    static async void OnAuthWriteRequested(GattLocalCharacteristic sender, GattWriteRequestedEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            var request = await args.GetRequestAsync();
            var data = ToBytes(request.Value);

            Console.WriteLine($"[Auth] {data.Length} バイト受信: {Convert.ToHexString(data)}");
            Console.WriteLine($"       UTF-8 として: {SafeUtf8(data)}");

            if (request.Option == GattWriteOption.WriteWithResponse)
                request.Respond();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Auth] 例外: {ex.Message}");
        }
        finally
        {
            deferral.Complete();
        }
    }

    static async void OnControlWriteRequested(GattLocalCharacteristic sender, GattWriteRequestedEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            var request = await args.GetRequestAsync();
            var data = ToBytes(request.Value);

            Console.WriteLine($"[Control] {data.Length} バイト受信: {Convert.ToHexString(data)}  ({request.Option})");

            // Goal.md の Control フォーマット: opcode, profile, buttonId, state
            if (data.Length >= 4)
            {
                string opcodeName = data[0] switch
                {
                    0x01 => "ボタン",
                    0x02 => "プロファイル切替",
                    0x03 => "アナログ値",
                    _ => "不明",
                };
                Console.WriteLine($"          opcode=0x{data[0]:X2}({opcodeName}) profile={data[1]} " +
                                  $"buttonId={data[2]} state={(data[3] == 1 ? "press" : "release")}");
            }
            else
            {
                Console.WriteLine("          ※ 4バイト未満。Control のフォーマットとしては不正。");
            }

            if (request.Option == GattWriteOption.WriteWithResponse)
                request.Respond();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Control] 例外: {ex.Message}");
        }
        finally
        {
            deferral.Complete();
        }
    }

    /// <summary>
    /// GATT を伴わない素のアドバタイズだけを試す。ここも失敗するなら
    /// GattServiceProvider ではなくアダプタ/ドライバ/無線側の問題。
    /// </summary>
    static async Task RunPublisherOnlyTestAsync()
    {
        Console.WriteLine("--- BluetoothLEAdvertisementPublisher 単体テスト ---");

        await TryPublishAsync("ManufacturerData のみ", ad =>
        {
            var writer = new DataWriter();
            writer.WriteBytes([0x01, 0x02, 0x03, 0x04]);
            ad.ManufacturerData.Add(new Windows.Devices.Bluetooth.Advertisement.BluetoothLEManufacturerData(
                0xFFFF, writer.DetachBuffer()));
        });

        await TryPublishAsync("128bit ServiceUuid のみ", ad => ad.ServiceUuids.Add(ServiceUuid));

        await TryPublishAsync("16bit ServiceUuid のみ", ad => ad.ServiceUuids.Add(
            new Guid("0000180f-0000-1000-8000-00805f9b34fb"))); // Battery Service
    }

    static async Task TryPublishAsync(string label,
        Action<Windows.Devices.Bluetooth.Advertisement.BluetoothLEAdvertisement> configure)
    {
        Console.WriteLine($"  [{label}]");
        var publisher = new Windows.Devices.Bluetooth.Advertisement.BluetoothLEAdvertisementPublisher();
        try
        {
            configure(publisher.Advertisement);
            publisher.StatusChanged += (sender, args) =>
                Console.WriteLine($"      状態={sender.Status} エラー={args.Error}");
            publisher.Start();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"      => [NG] Start で例外: {ex.GetType().Name}: {ex.Message}");
            Console.WriteLine();
            return;
        }

        await Task.Delay(3000);
        var status = publisher.Status;
        Console.WriteLine($"      => {status} " +
            (status == Windows.Devices.Bluetooth.Advertisement.BluetoothLEAdvertisementPublisherStatus.Started
                ? "[OK]" : "[NG]"));
        try { publisher.Stop(); } catch { }
        await Task.Delay(500);
        Console.WriteLine();
    }

    /// <summary>
    /// アドバタイズパラメータの組み合わせを順に試して、どれなら Started を維持できるかを調べる。
    /// Aborted の原因切り分け用。
    /// </summary>
    static async Task RunAdvertisingMatrixAsync(GattServiceProvider provider)
    {
        Console.WriteLine($"マシン名: {Environment.MachineName} ({Encoding.UTF8.GetByteCount(Environment.MachineName)} バイト)");
        Console.WriteLine("フラグ(3) + 128bit UUID(18) = 21 バイト。名前を載せると 31 バイト枠を超えやすい。");
        Console.WriteLine();

        (bool connectable, bool discoverable)[] combos =
        [
            (true, true),
            (true, false),
            (false, true),
            (false, false),
        ];

        foreach (var (connectable, discoverable) in combos)
        {
            Console.WriteLine($"--- IsConnectable={connectable}, IsDiscoverable={discoverable} ---");

            // 一度 Aborted になった provider は再利用しても復帰しないため、
            // 組み合わせごとに作り直す。
            var createResult = await GattServiceProvider.CreateAsync(ServiceUuid);
            if (createResult.Error != BluetoothError.Success)
            {
                Console.WriteLine($"    サービス作成に失敗: {createResult.Error}");
                Console.WriteLine();
                continue;
            }

            var fresh = createResult.ServiceProvider;
            await CreateCharacteristicsAsync(fresh, verbose: false);

            try
            {
                fresh.StartAdvertising(new GattServiceProviderAdvertisingParameters
                {
                    IsConnectable = connectable,
                    IsDiscoverable = discoverable,
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"    StartAdvertising で例外: {ex.Message}");
                Console.WriteLine();
                continue;
            }

            // 状態が落ち着くまで待ってから確認する
            for (int i = 1; i <= 3; i++)
            {
                await Task.Delay(1000);
                Console.WriteLine($"    {i} 秒: {fresh.AdvertisementStatus}");
            }

            var status = fresh.AdvertisementStatus;
            Console.WriteLine($"    => {status} {(status == GattServiceProviderAdvertisementStatus.Started ? "[OK]" : "[NG]")}");

            try { fresh.StopAdvertising(); } catch { }
            await Task.Delay(1000);
            Console.WriteLine();
        }
    }

    static async Task RunConsoleLoopAsync(GattServiceProvider provider, int autoExitSeconds)
    {
        // --seconds 指定時、または入力がリダイレクトされていて ReadKey が使えない場合は
        // アドバタイズ状態を毎秒表示しながら待つ。状態が Started のまま維持されるかを見る。
        if (autoExitSeconds > 0 || Console.IsInputRedirected)
        {
            int limit = autoExitSeconds > 0 ? autoExitSeconds : 30;
            Console.WriteLine($"(キー操作なしモード: {limit} 秒間動作。購読者がいれば5秒ごとに State を通知します)");
            for (int i = 1; i <= limit; i++)
            {
                await Task.Delay(1000);

                // スマホ側の Notify 受信も検証したいので、購読者がいれば定期的に送る
                if (i % 5 == 0 && _state.SubscribedClients.Count > 0)
                    await SendTestNotificationAsync();
            }
            return;
        }

        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key is ConsoleKey.Q or ConsoleKey.Enter)
                return;

            if (key.Key == ConsoleKey.N)
                await SendTestNotificationAsync();
        }
    }

    static async Task SendTestNotificationAsync()
    {
        if (_state.SubscribedClients.Count == 0)
        {
            Console.WriteLine("[State] 購読しているクライアントがいません。");
            return;
        }

        // Goal.md の State opcode 0x10 = レイアウト送信開始 {profile, cols, rows}
        var payload = new byte[] { 0x10, 0x00, DefaultCols, DefaultRows, (byte)(++_notifyCounter) };
        var results = await _state.NotifyValueAsync(ToBuffer(payload));

        Console.WriteLine($"[State] 通知送信: {Convert.ToHexString(payload)}");
        foreach (var r in results)
            Console.WriteLine($"        -> {r.SubscribedClient.Session.DeviceId.Id}: {r.Status}");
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

    static string SafeUtf8(byte[] data)
    {
        try
        {
            var s = Encoding.UTF8.GetString(data);
            return s.Any(char.IsControl) ? "(表示不可)" : s;
        }
        catch
        {
            return "(デコード不可)";
        }
    }
}
