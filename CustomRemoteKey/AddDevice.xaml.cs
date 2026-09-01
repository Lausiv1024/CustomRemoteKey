using CustomRemoteKey.Ble;
using CustomRemoteKey.Ble.Security;
using QRCoder;
using System;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace CustomRemoteKey
{
    /// <summary>
    /// アプリ層ペアリングの PC 側 UI (Goal.md「初回ペアリング」)。
    ///
    /// この画面を開いている間だけペアリング要求を受け付ける。閉じれば受け付けなくなるので、
    /// ユーザーが意図していないときに勝手にペアリングされることはない。
    ///
    /// 流れ:
    ///   1. エフェメラルな ECDH 鍵ペアを作り、公開鍵と BLE アドレスを QR で表示する
    ///   2. スマホが QR を読み、自分の公開鍵を Auth へ書き込む
    ///   3. 双方が共有秘密から PairingKey を導出し、そこから 6 桁の確認コードを作る
    ///   4. 両画面のコードが一致していることをユーザーが目視で確認する
    ///   5. 一致していれば PairingKey を設定ファイルへ保存する
    /// </summary>
    public partial class AddDevice : Window
    {
        ECDiffieHellman ecdh;
        byte[] pcPublicKey;
        string bleAddress;

        // 確認待ちのペアリング結果。ユーザーが「一致する」を押すまで保存しない。
        byte[] pendingPairingKey;
        Guid pendingDeviceId;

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
                QrPanel.Visibility = Visibility.Collapsed;
                return;
            }

            ecdh = CrkCrypto.CreateEphemeralKey();
            pcPublicKey = CrkCrypto.ExportPublicKey(ecdh);
            bleAddress = PairingQr.FormatAddress(ble.BluetoothAddress);

            try
            {
                QRImg.Source = RenderQr(PairingQr.Build(pcPublicKey, ble.BluetoothAddress));
            }
            catch (Exception ex)
            {
                Guide.Text = "QR の生成に失敗しました: " + ex.Message;
                return;
            }

            AddressText.Text = PairingQr.ToDisplayAddress(bleAddress);
            ble.BeginPairing(OnPairRequested);
        }

        /// <summary>
        /// スマホからペアリング要求が届いたとき。BLE のスレッドから呼ばれる。
        /// </summary>
        PairingResult OnPairRequested(byte[] phonePublicKey, string deviceName)
        {
            // 「やり直す」でこのフィールドは差し替わる。BLE のスレッドから読むので、
            // 途中で null にされないよう先に取り出しておく。
            var self = ecdh;
            var selfPublicKey = pcPublicKey;
            if (self == null || selfPublicKey == null)
                return PairingResult.Reject(CrkProtocol.PairNotPairing);

            byte[] pairingKey;
            try
            {
                // 曲線上に無い点を渡された場合はここで例外になる (ImportPublicKey が検証する)
                using (var peer = CrkCrypto.ImportPublicKey(phonePublicKey))
                {
                    pairingKey = CrkCrypto.DerivePairingKey(self, peer, selfPublicKey, phonePublicKey);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("ペアリング鍵の導出に失敗: {0}", ex.Message);
                return PairingResult.Reject(CrkProtocol.PairBadRequest);
            }

            // デバイスIDはここで採番してスマホに返す。以降スマホはこの ID を名乗る。
            var deviceId = Guid.NewGuid();
            Dispatcher.Invoke(() => ShowConfirmCode(pairingKey, deviceId, deviceName));
            return PairingResult.Accept(deviceId);
        }

        void ShowConfirmCode(byte[] pairingKey, Guid deviceId, string deviceName)
        {
            pendingPairingKey = pairingKey;
            pendingDeviceId = deviceId;

            ConfirmCode.Text = CrkCrypto.DeriveConfirmCode(pairingKey);

            // スマホが名乗った名前は、この時点ではまだ認証されていない。
            // 登録名の初期値として使うだけで、ユーザーが書き換えられる。
            DeviceNameBox.Text = string.IsNullOrWhiteSpace(deviceName) ? "スマートフォン" : deviceName.Trim();

            Guide.Text = "スマホに表示されている6桁のコードと見比べてください。\n"
                       + "一致していなければ登録せず、やり直してください。";
            QrPanel.Visibility = Visibility.Collapsed;
            ConfirmPanel.Visibility = Visibility.Visible;

            Activate();
            DeviceNameBox.Focus();
            DeviceNameBox.SelectAll();
        }

        void Register_Click(object sender, RoutedEventArgs e)
        {
            if (pendingPairingKey == null) return;

            string name = DeviceNameBox.Text.Trim();
            if (name.Length == 0) name = "スマートフォン";

            MainWindow.Instance.RegisterPairedDevice(
                pendingDeviceId, name, bleAddress, Convert.ToBase64String(pendingPairingKey));
            Console.WriteLine("デバイスを登録しました: {0} ({1})", name, pendingDeviceId);

            Close();
        }

        /// <summary>
        /// コードが一致しなかったときは鍵を捨てて最初からやり直す。
        /// 途中で中間者が入っていた場合に備え、鍵ペアも作り直す。
        /// </summary>
        void Retry_Click(object sender, RoutedEventArgs e)
        {
            Cleanup();

            ConfirmPanel.Visibility = Visibility.Collapsed;
            QrPanel.Visibility = Visibility.Visible;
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

            ecdh?.Dispose();
            ecdh = null;
            pcPublicKey = null;
        }

        /// <summary>
        /// QR を描く。System.Drawing に依存しない PngByteQRCode を使う。
        /// </summary>
        static BitmapImage RenderQr(string payload)
        {
            using (var generator = new QRCodeGenerator())
            using (var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M))
            {
                byte[] png = new PngByteQRCode(data).GetGraphic(8);

                var image = new BitmapImage();
                image.BeginInit();
                image.StreamSource = new MemoryStream(png);
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.EndInit();
                image.Freeze();
                return image;
            }
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) this.Close();
        }
    }
}
