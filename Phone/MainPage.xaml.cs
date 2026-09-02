using System.Diagnostics;
using Phone.Ble;
using Phone.Ble.Security;

namespace Phone
{
    public partial class MainPage : ContentPage
    {
        bool[,] hapticCooldown;
        private const int ProfileCount = 6;

        //TODO Phase 6: グリッドサイズはプロファイルごとに可変。
        //              Info / State (0x10) で PC から受け取った cols, rows で組み立てる。
        //              それまでの暫定値として既定の 4x5 を使う。
        private const int ButtonCountX = 4;
        private const int ButtonCountY = 5;

        private int ProfileMode = 0;

        readonly BleCentral _ble = new();
        readonly List<string> _logLines = new();

        /// <summary>ペアリング画面 (QRReading) から使う。</summary>
        internal BleCentral Ble => _ble;

        // ペアリング済みの PC。BLE アドレスが分かるとスキャンを飛ばして直結できる。
        PairedPc _pairedPc;

        // PC から届いたボタンラベル。プロファイルを切り替えても正しく出せるよう保持する。
        readonly Dictionary<(int Profile, int ButtonId), string> _labels = new();

        public static MainPage Instance { get; private set; }

        public MainPage()
        {
            InitializeComponent();

            for (int i = 0; i < ProfileCount; i++)
            {
                ProfileSelect.ColumnDefinitions.Add(new ColumnDefinition());
                Button but = new Button();
                but.Text = (i + 1).ToString();
                but.Margin = new Thickness(4);
                but.Pressed += OnProfileButtonPressed;
                Grid.SetColumn(but, i);
                ProfileSelect.Children.Add(but);
            }

            hapticCooldown = new bool[ButtonCountX, ButtonCountY];

            for (int i = 0; i < ButtonCountX; i++) ControlButtonDeck.AddColumnDefinition(new ColumnDefinition());
            for (int i = 0; i < ButtonCountY + 1; i++) ControlButtonDeck.AddRowDefinition(new RowDefinition());
            for (int i = 0; i < ButtonCountX * ButtonCountY; i++)
            {
                var button = new Button();

                button.Text = i.ToString();
                button.Margin = new Thickness(6);
                button.Released += ControlButtonUp;
                button.Pressed += ControlButtonDown;
                Grid.SetColumn(button, i % ButtonCountX);
                Grid.SetRow(button, i / ButtonCountX);
                ControlButtonDeck.Children.Add(button);
            }

            //TODO 未決: アナログ入力をプロトコルに含めるか決まっていない (Control opcode 0x03)
            Slider slider = new Slider();
            slider.Margin = new Thickness(10);
            Grid.SetRow(slider, ButtonCountY);
            Grid.SetColumnSpan(slider, ButtonCountX);
            ControlButtonDeck.Children.Add(slider);

            _ble.Log += AppendLog;
            _ble.StateReceived += OnStateReceived;

            Instance = this;
        }

        /// <summary>PC からの State 通知を処理する。</summary>
        void OnStateReceived(byte[] data)
        {
            if (data.Length < 1) return;

            switch (data[0])
            {
                case CrkProtocol.OpLayoutBegin:
                    // [1]=profile [2]=cols [3]=rows [4]=sliderCount
                    // 空ラベルは送られてこないので、ここで一旦破棄しないと
                    // PC 側で消したラベルが残ってしまう。
                    if (data.Length < 2) return;
                    int begin = data[1];
                    foreach (var key in _labels.Keys.Where(k => k.Profile == begin).ToList())
                        _labels.Remove(key);
                    //TODO Phase 6: data[2]=cols, data[3]=rows, data[4]=sliderCount で
                    //              グリッドとスライダーを組み直す
                    break;

                case CrkProtocol.OpLayoutEnd:
                    if (data.Length < 2) return;
                    int end = data[1];
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        if (end == ProfileMode) RefreshLabels();
                    });
                    break;

                case CrkProtocol.OpButtonLabel:
                    // [0]=opcode [1]=profile [2]=buttonId [3..]=UTF-8 のラベル
                    if (data.Length < 3) return;
                    int profile = data[1];
                    int buttonId = data[2];
                    string label = data.Length > 3
                        ? System.Text.Encoding.UTF8.GetString(data, 3, data.Length - 3)
                        : string.Empty;

                    _labels[(profile, buttonId)] = label;
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        if (profile == ProfileMode) ApplyLabel(buttonId, label);
                    });
                    break;

                    //TODO Phase 6: 0x10/0x12 (レイアウト一括送信)、0x13 (プロファイル変更通知)、
                    //              0x15/0x16 (スライダー) にも対応する
            }
        }

        void ApplyLabel(int buttonId, string label)
        {
            var button = GetControlButtonById(buttonId);
            if (button == null) return;

            // ラベル未設定のボタンは、デバッグしやすいよう通し番号を出しておく
            button.Text = string.IsNullOrEmpty(label) ? buttonId.ToString() : label;
        }

        /// <summary>プロファイル切り替え時に、そのプロファイルのラベルを貼り直す。</summary>
        void RefreshLabels()
        {
            for (int i = 0; i < ButtonCountX * ButtonCountY; i++)
                ApplyLabel(i, _labels.TryGetValue((ProfileMode, i), out var label) ? label : null);
        }

        Button GetControlButtonById(int buttonId) =>
            GetControlButton(buttonId % ButtonCountX, buttonId / ButtonCountX);

        void AppendLog(string message)
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                _logLines.Add($"{DateTime.Now:HH:mm:ss.fff} {message}");
                if (_logLines.Count > 60) _logLines.RemoveRange(0, _logLines.Count - 60);
                LogLabel.Text = string.Join("\n", _logLines);
                LogScroll.ScrollToAsync(0, LogLabel.Height, false);
                UpdateConnectionState();
            });
        }

        void UpdateConnectionState()
        {
            // 認証済みかどうかは黙って隠さない。未認証だと PC がボタンを捨てるので、
            // 「繋がっているのに効かない」の理由がここに出ていないと分からなくなる。
            string name = _pairedPc?.Name;
            if (string.IsNullOrWhiteSpace(name)) name = "PC";

            if (_ble.IsConnected)
                ConnectionState.Text = _ble.IsAuthenticated ? $"接続済み ({name})" : $"接続済み ({name} / 未認証)";
            else if (_pairedPc is null)
                ConnectionState.Text = "未接続 (未ペアリング)";
            else
                ConnectionState.Text = $"未接続 ({name})";

            ConnectButton.Text = _ble.IsConnected ? "切断" : "接続";
        }

        private async void ConnectButton_Clicked(object sender, EventArgs e)
        {
            ConnectButton.IsEnabled = false;
            try
            {
                if (_ble.IsConnected)
                {
                    await _ble.DisconnectAsync();
                }
                else
                {
                    if (!await BlePermissions.RequestAsync())
                    {
                        AppendLog("BLE の権限が許可されませんでした。");
                        return;
                    }
                    await _ble.ConnectAsync(_pairedPc);
                }
            }
            finally
            {
                ConnectButton.IsEnabled = true;
                UpdateConnectionState();
            }
        }

        private Button GetControlButton(int column, int row)
        {
            if (row >= ButtonCountY || column >= ButtonCountX) return null;
            return ControlButtonDeck.Children.Cast<Button>()
                .Where(b => Grid.GetRow(b) == row && Grid.GetColumn(b) == column).FirstOrDefault();
        }

        static int ButtonIdOf(Button button) =>
            Grid.GetRow(button) * ButtonCountX + Grid.GetColumn(button);

        private async void OnProfileButtonPressed(object sender, EventArgs e)
        {
            var button = sender as Button;
            ProfileMode = Grid.GetColumn(button);
            HapticFeedback.Default.Perform(HapticFeedbackType.LongPress);
            RefreshLabels();
            await _ble.SendProfileChangeAsync(ProfileMode);
        }

        private async void ControlButtonDown(object sender, EventArgs e)
        {
            HapticFeedback.Default.Perform(HapticFeedbackType.LongPress);
            Button button = (Button)sender;
            await _ble.SendButtonAsync(ProfileMode, ButtonIdOf(button), pressed: true);

            hapticCooldown[Grid.GetColumn(button), Grid.GetRow(button)] = true;
            await Task.Delay(100);
            hapticCooldown[Grid.GetColumn(button), Grid.GetRow(button)] = false;
        }

        private async void ControlButtonUp(object sender, EventArgs e)
        {
            Button button = (Button)sender;
            await _ble.SendButtonAsync(ProfileMode, ButtonIdOf(button), pressed: false);

            if (!hapticCooldown[Grid.GetColumn(button), Grid.GetRow(button)])
                HapticFeedback.Default.Perform(HapticFeedbackType.Click);
        }

        private async void ContentPage_Disappearing(object sender, EventArgs e)
        {
#if ANDROID
            DeviceDisplay.Current.KeepScreenOn = false;
#endif
            await _ble.DisconnectAsync();
            Debug.WriteLine("Disappearing");
        }

        private async void ContentPage_Appearing(object sender, EventArgs e)
        {
            DeviceDisplay.Current.KeepScreenOn = true;
            UpdateConnectionState();

            // ペアリングや PC の切り替えから戻ってきた直後も拾えるよう、
            // 表示のたびに読み直す。
            _pairedPc = await PairingStore.LoadSelectedAsync();

            // 設定画面でつなぐ相手を変えたのに、繋ぎっぱなしだと前の PC を
            // 操作し続けてしまう。相手が変わっていたら先に切る。
            if (_ble.IsConnected && _ble.ConnectedAddress != _pairedPc?.BleAddress)
            {
                AppendLog("つなぐ相手が変わったので切断します。");
                await _ble.DisconnectAsync();
            }

            UpdateConnectionState();
        }

        private async void ToolbarItem_Clicked(object sender, EventArgs e)
        {
            await Navigation.PushAsync(new SettingPage());
        }
    }
}
