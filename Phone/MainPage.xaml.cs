using System.Diagnostics;
using Phone.Ble;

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

            Instance = this;
        }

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
            ConnectionState.Text = _ble.IsConnected ? "接続済み" : "未接続";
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
                    await _ble.ConnectAsync();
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

        private void ContentPage_Appearing(object sender, EventArgs e)
        {
            DeviceDisplay.Current.KeepScreenOn = true;
            UpdateConnectionState();
        }

        private async void ToolbarItem_Clicked(object sender, EventArgs e)
        {
            await Navigation.PushAsync(new SettingPage());
        }
    }
}
