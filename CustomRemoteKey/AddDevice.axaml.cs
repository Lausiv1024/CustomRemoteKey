using CustomRemoteKey.Ble;
using CustomRemoteKey.Ble.Security;
using CustomRemoteKey.Model;
using QRCoder;
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace CustomRemoteKey
{
    /// <summary>
    /// アプリ層ペアリングの PC 側 UI (Goal.md「初回ペアリング」)。
    ///
    /// この画面を開いている間だけペアリング要求を受け付ける。閉じれば受け付けなくなるので、
    /// ユーザーが意図していないときに勝手にペアリングされることはない。
    ///
    /// 流れ:
    ///   1. エフェメラルな ECDH 鍵ペアと ML-KEM-768 鍵ペアを作り、その公開鍵の束の
    ///      ハッシュと BLE アドレスを QR で表示する (プロトコル v5、耐量子のハイブリッド)
    ///   2. スマホが QR を読み、BLE で鍵の束を受け取ってハッシュを照合し、
    ///      ML-KEM の暗号文と自分の ECDH 公開鍵を Auth へ書き込む
    ///   3. 双方が 2 つの共有秘密から PairingKey を導出し、そこから 6 桁の確認コードを作る
    ///   4. 両画面のコードが一致していることをユーザーが目視で確認する
    ///   5. 一致していれば PairingKey を設定ファイルへ保存する
    /// </summary>
    public partial class AddDevice : Window
    {
        CrkCrypto.PcPairingKeys pairingKeys;
        string bleAddress;

        // 確認待ちのペアリング結果。ユーザーが「一致する」を押すまで保存しない。
        byte[] pendingPairingKey;
        Guid pendingDeviceId;

        // 「登録先」の選択肢。添字は TargetBox の項目と揃える。先頭は null (新しく追加)。
        readonly List<DeviceConfig> targets = new List<DeviceConfig>();
        string suggestedName;

        static BlePeripheral Ble => MainWindow.Instance?.Ble;

        public AddDevice()
        {
            InitializeComponent();
            Loaded += (s, e) => StartPairing();
            Closed += (s, e) => Cleanup();
        }

        void StartPairing()
        {
            var ble = Ble;
            if (ble == null || !ble.IsRunning)
            {
                Guide.Text = "BLE サーバが起動していないため、ペアリングできません。\n"
                           + "Bluetooth をオンにしてアプリを起動し直してください。";
                QrPanel.IsVisible = false;
                return;
            }

            bleAddress = PairingQr.FormatAddress(ble.BluetoothAddress);

            try
            {
                pairingKeys = CrkCrypto.CreatePcPairingKeys();
                QRImg.Source = RenderQr(PairingQr.Build(pairingKeys.Fingerprint, ble.BluetoothAddress));
            }
            catch (Exception ex)
            {
                Guide.Text = "QR の生成に失敗しました: " + ex.Message;
                return;
            }

            AddressText.Text = PairingQr.ToDisplayAddress(bleAddress);
            ble.BeginPairing(pairingKeys.Bundle, OnPairRequested);
        }

        /// <summary>
        /// スマホからペアリング要求が届いたとき。BLE のスレッドから呼ばれる。
        /// </summary>
        PairingResult OnPairRequested(byte[] phoneKeyBundle, string deviceName)
        {
            // 「やり直す」でこのフィールドは差し替わる。BLE のスレッドから読むので、
            // 途中で null にされないよう先に取り出しておく。
            var keys = pairingKeys;
            if (keys == null)
                return PairingResult.Reject(CrkProtocol.PairNotPairing);

            byte[] pairingKey;
            try
            {
                pairingKey = CrkCrypto.DerivePcPairingKey(keys, phoneKeyBundle);
            }
            catch (ObjectDisposedException)
            {
                // 導出の途中で「やり直す」や画面を閉じる操作が入った
                return PairingResult.Reject(CrkProtocol.PairNotPairing);
            }
            catch (Exception ex)
            {
                Console.WriteLine("ペアリング鍵の導出に失敗: {0}", ex.Message);
                return PairingResult.Reject(CrkProtocol.PairBadRequest);
            }

            // デバイスIDはここで採番してスマホに返す。以降スマホはこの ID を名乗る。
            var deviceId = Guid.NewGuid();
            Dispatcher.UIThread.Invoke(() => ShowConfirmCode(pairingKey, deviceId, deviceName));
            return PairingResult.Accept(deviceId);
        }

        void ShowConfirmCode(byte[] pairingKey, Guid deviceId, string deviceName)
        {
            pendingPairingKey = pairingKey;
            pendingDeviceId = deviceId;

            ConfirmCode.Text = CrkCrypto.DeriveConfirmCode(pairingKey);

            // スマホが名乗った名前は、この時点ではまだ認証されていない。
            // 登録名の初期値として使うだけで、ユーザーが書き換えられる。
            suggestedName = string.IsNullOrWhiteSpace(deviceName) ? "スマートフォン" : deviceName.Trim();
            DeviceNameBox.Text = suggestedName;
            PopulateTargets();

            Guide.Text = "スマホに表示されている6桁のコードと見比べてください。\n"
                       + "一致していなければ登録せず、やり直してください。";
            QrPanel.IsVisible = false;
            ConfirmPanel.IsVisible = true;

            Activate();
            DeviceNameBox.Focus();
            DeviceNameBox.SelectAll();
        }

        void Register_Click(object sender, RoutedEventArgs e)
        {
            if (pendingPairingKey == null) return;

            string name = DeviceNameBox.Text.Trim();
            if (name.Length == 0) name = "スマートフォン";

            var replace = SelectedTarget;
            MainWindow.Instance.RegisterPairedDevice(
                pendingDeviceId, name, bleAddress, Convert.ToBase64String(pendingPairingKey), replace?.Id);
            Console.WriteLine("デバイスを登録しました: {0} ({1}){2}", name, pendingDeviceId,
                replace != null ? " ※ 既存のデバイスの設定を引き継ぎ" : "");

            Close();
        }

        DeviceConfig SelectedTarget
        {
            get
            {
                int index = TargetBox.SelectedIndex;
                return index >= 0 && index < targets.Count ? targets[index] : null;
            }
        }

        /// <summary>
        /// 「登録先」の選択肢を作る。ペアリング済みのデバイスが無ければ出さない。
        ///
        /// 既定は「新しく追加」。ただしペアリング済みが旧方式の 1 台だけのときは、
        /// 同じスマホでの移行とみなしてそれを選んでおく (画面に出るので取り違えれば直せる)。
        /// 別のスマホの項目を誤って置き換えると、そのスマホは繋がらなくなる
        /// (設定は残るので、そのスマホでペアリングし直せば戻る)。
        /// </summary>
        void PopulateTargets()
        {
            targets.Clear();
            var items = new List<string>();

            targets.Add(null);
            items.Add("新しいデバイスとして追加");

            var paired = MainWindow.Instance?.PairedDevices ?? Array.Empty<DeviceConfig>();
            foreach (var device in paired)
            {
                targets.Add(device);
                bool legacy = device.PairingVersion < DeviceConfig.HybridPairingVersion;
                items.Add(string.Format("「{0}」を置き換える{1}", device.Name, legacy ? " (旧方式の鍵)" : ""));
            }

            TargetBox.ItemsSource = items;
            TargetPanel.IsVisible = paired.Count > 0;

            bool singleLegacy = paired.Count == 1 && paired[0].PairingVersion < DeviceConfig.HybridPairingVersion;
            TargetBox.SelectedIndex = singleLegacy ? 1 : 0;
            UpdateTargetNote();
        }

        void TargetBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ConfirmPanel.IsVisible) return;

            // 置き換えるなら今の名前を、新しく足すならスマホが名乗った名前を初期値にする
            var target = SelectedTarget;
            DeviceNameBox.Text = target != null ? target.Name : suggestedName;
            UpdateTargetNote();
        }

        void UpdateTargetNote()
        {
            TargetNote.Text = SelectedTarget != null
                ? "ボタンとスライダーの設定はそのまま引き継ぎます。置き換え前の鍵は使えなくなるので、"
                  + "そのデバイスとして繋いでいたスマホは、このスマホでなければ繋がらなくなります。"
                : "新しいデバイスとして、初期状態のボタン配置で追加します。";
        }

        /// <summary>
        /// コードが一致しなかったときは鍵を捨てて最初からやり直す。
        /// 途中で中間者が入っていた場合に備え、鍵ペアも作り直す。
        /// </summary>
        void Retry_Click(object sender, RoutedEventArgs e)
        {
            Cleanup();

            ConfirmPanel.IsVisible = false;
            TargetPanel.IsVisible = false;
            QrPanel.IsVisible = true;
            Guide.Text = "スマホの「設定 > PCの追加」からこの QR を読み取ってください。";

            StartPairing();
        }

        void Cleanup()
        {
            Ble?.EndPairing();

            if (pendingPairingKey != null)
            {
                CryptographicOperations.ZeroMemory(pendingPairingKey);
                pendingPairingKey = null;
            }

            pairingKeys?.Dispose();
            pairingKeys = null;
        }

        /// <summary>
        /// QR を描く。System.Drawing に依存しない PngByteQRCode を使う。
        /// </summary>
        static Bitmap RenderQr(string payload)
        {
            using (var generator = new QRCodeGenerator())
            using (var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M))
            {
                byte[] png = new PngByteQRCode(data).GetGraphic(8);

                // Avalonia の Bitmap は渡したストリームをその場で読み切るので、
                // using で閉じてよい (WPF の BitmapImage と違って
                // CacheOption や Freeze の作法は要らない)。
                using (var stream = new MemoryStream(png))
                    return new Bitmap(stream);
            }
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) this.Close();
        }
    }
}
