using CustomRemoteKey.Behaviours;
using CustomRemoteKey.Ble;
using CustomRemoteKey.Native;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Threading;
using System.Windows.Shapes;

namespace CustomRemoteKey
{
    /// <summary>
    /// MainWindow.xaml の相互作用ロジック
    /// </summary>
    public partial class MainWindow : Window
    {
        public static MainWindow Instance { get; private set; }

        private const int ButtonCountX = DeviceProperty.DefaultCols;
        private const int ButtonCountY = DeviceProperty.DefaultRows;
        Style ButtonDefault;

        readonly BlePeripheral ble = new BlePeripheral();

        /// <summary>
        /// press だけ届いて release が落ちるとキーが押しっぱなしになる。
        /// Control は WriteWithoutResponse (ACK なし) なので実際に起こりうる。
        ///
        /// スマホは押しっぱなしの間 500ms ごとに press を再送してくる。
        /// それが 3 回続けて途切れたら release を取りこぼしたとみなす。
        /// キープアライブがあるので、正当な長押しを打ち切ることはない。
        /// </summary>
        static readonly TimeSpan StuckKeyTimeout = TimeSpan.FromMilliseconds(1500);

        // press したときの Behaviour インスタンスをそのまま覚えておく。
        // 押下中に割り当てが変わっても、release を取り違えない。
        readonly Dictionary<(int Profile, int ButtonId), (DateTime At, BehaviourBase Behaviour)> pressedButtons =
            new Dictionary<(int, int), (DateTime, BehaviourBase)>();
        DispatcherTimer stuckKeyWatchdog;

        int currentProfileMode = 0;
        int selectedButtonX = -1, selectedButtonY = -1;

        bool NotSelected => selectedButtonX == -1 && selectedButtonY == -1;
        internal bool IsInHotKeySetting = false;

        //現在設定中のデバイス
        int currentDevice = -1;

        public List<DeviceProperty> devices = new List<DeviceProperty>();

        readonly KeyboardHook hook;

        public MainWindow()
        {
            InitializeComponent();
            
            this.Hide();
#if DEBUG
            this.Show();
#endif

            for (int i = 0; i < ButtonCountX; i++)
                Buttons.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < ButtonCountY; i++)
                Buttons.RowDefinitions.Add(new RowDefinition());
            int count = 0;
            for (int x = 0; x < ButtonCountX; x++)
            {
                for (int y = 0; y < ButtonCountY; y++)
                {
                    var but = new Button();
                    Grid.SetRow(but, y);
                    Grid.SetColumn(but, x);
                    but.HorizontalAlignment = HorizontalAlignment.Stretch;
                    but.VerticalAlignment = VerticalAlignment.Stretch;
                    but.Margin = new Thickness(10);
                    
                    but.Click += (s, e) =>
                    {
                        Button button =(Button) s;
                        var a = Buttons.Children.Cast<Button>();
                        foreach (var b in a)
                        {
                            b.Style = ButtonDefault;
                        }
                        
                        button.Style =(Style) FindResource("AccentButtonStyle");
                        Console.WriteLine("Button Clicked Row : {0} Column : {1}", Grid.GetRow(button), Grid.GetColumn(button));
                        selectedButtonX = Grid.GetColumn(button);
                        selectedButtonY = Grid.GetRow(button);
                        var d = devices[currentDevice];
                        
                        ProfName.Text = d.ButtonName[currentProfileMode, selectedButtonX + selectedButtonY * 4];
                        setUISelectionFromBehaviour(d.Behaviours[currentProfileMode, selectedButtonX + selectedButtonY * 4]);
                    };
                    Buttons.Children.Add(but);
                    
                    count++;
                    Activated += (s, e) =>
                    {
                        if (!hook.IsHooking) hook.Hook();
                    };
                    Deactivated +=(s, e) =>{
                        if (hook.IsHooking) hook.Unhook();
                    };
                }
                ButtonDefault = ((Button) Buttons.Children[0]).Style;
            }
            //TODO Phase 5: ダミーデバイス。設定ファイルからの読み込みに置き換える
            devices.Add(new DeviceProperty() { Id = Guid.NewGuid(), Name = "Sample"});

            SelectDevice.ContextMenu = new ContextMenu();
            SelectDevice.Click += (s, e) => SelectDevice.ContextMenu.IsOpen = true;
            
            var item = new MenuItem();
            item.Header = "デバイスの追加";
            item.Click += (s, e) =>
            {
                var dialog = new AddDevice();
                dialog.ShowDialog();
            };
            SelectDevice.ContextMenu.Items.Add(item);
            currentDevice = 0;
            foreach (var device in devices)
            {
                AddNewDevice(device);
            }
            if (currentDevice >= 0)
            {
                SelectDevice.Content = devices[currentDevice].Name;
                LoadProfile();
            }

            Instance = this;

            hook = new KeyboardHook();
            hook.KeyDownEvent += Hook_KeyDownEvent;
            hook.KeyUpEvent += (s, e) =>
            {
                if (NotSelected) return;
                var behaviour1 = devices[currentDevice].Behaviours[currentProfileMode, selectedButtonX + selectedButtonY * 4];
                if (behaviour1 != null && behaviour1 is InputHotKey)
                {
                    var hotkey = behaviour1 as InputHotKey;
                    hotkey.KeySettingComplete();
                }

                IsInHotKeySetting = false;
            };
            hook.Hook();

            StartBle();
        }

        private void Hook_KeyDownEvent(object sender, KeyboardHook.KeyEventArg e)
        {
            Console.WriteLine("KeyCode : {0}", e.KeyCode);
            e.TrashInput = IsInHotKeySetting;
            if (IsInHotKeySetting && !NotSelected)
            {
                var behaviour = devices[currentDevice].Behaviours[currentProfileMode, selectedButtonX + selectedButtonY * 4];
                if (behaviour != null && behaviour is InputHotKey)
                {
                    var hotkey = behaviour as InputHotKey;
                    if (e.KeyCode == 160 || e.KeyCode == 161)
                        hotkey.HasShift = true;
                    else if (e.KeyCode == 162 || e.KeyCode == 163)
                        hotkey.HasCtrl = true;
                    else if (e.KeyCode == 164 || e.KeyCode == 165)
                        hotkey.HasAlt = true;
                    else if (e.KeyCode == 91 || e.KeyCode == 92)
                        hotkey.HasWin = true;
                    hotkey.setKeyCode(e.KeyCode);
                }
            }
        }

        private void AddNewDevice(DeviceProperty device)
        {
            var d = new MenuItem();
            d.Header = device.Name;
            d.Click += (s, e) =>
            {
                var item12 = (MenuItem)s;
                SelectDevice.Content = item12.Header;
            };
            SelectDevice.ContextMenu.Items.Add(d);
        }

        private void LoadProfile()
        {
            for (int i = 0; i < 20; i++)
            {
                GetControlButton(i % 4, i / 4).Content =
                 devices[currentDevice].ButtonName[currentProfileMode, i];
            }
            if (selectedButtonX < 0 || selectedButtonY < 0) return;
            ProfName.Text = devices[currentDevice].ButtonName[currentProfileMode, selectedButtonX + selectedButtonY * 4];
        }

        private Button GetControlButton(int column, int row)
        {
            if (row >= ButtonCountY || column >= ButtonCountX) return null;
            return Buttons.Children.Cast<Button>()
                .Where(b => Grid.GetRow(b) == row && Grid.GetColumn(b) == column).FirstOrDefault();
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            e.Cancel = true;

            this.Hide();
#if DEBUG
            Close_Click(null, null);
#endif
        }

        private void OnProfileButtonClicked(object sender, RoutedEventArgs e)
        {
            Button but  = (Button) sender;
            int profileIndex = Grid.GetColumn(but);
            currentProfileMode = profileIndex;
            Console.WriteLine("Profile {0}", profileIndex);
            LoadProfile();
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            stuckKeyWatchdog?.Stop();
            ReleaseAllPressed();
            ble.Stop();
            hook.Unhook();
            Application.Current.Shutdown();
        }

        private void ProfName_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (selectedButtonX < 0 || selectedButtonY < 0) return;
            var button = GetControlButton(selectedButtonX, selectedButtonY);
            button.Content = ((TextBox) sender).Text;
            devices[currentDevice].ButtonName[currentProfileMode, selectedButtonX + selectedButtonY * 4] = (string)button.Content;
        }

        /// <summary>
        /// ボタン名を入力して Enter で、そのボタンのラベルをスマホへ送る。
        /// TODO Phase 6: 接続時やプロファイル構成の変更時に全ラベルを一括送信する
        ///               (0x10〜0x12)。現状は Enter を押したものだけが反映される。
        /// </summary>
        private async void ProfName_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;

            if (NotSelected || currentDevice < 0) return;

            int buttonId = selectedButtonX + selectedButtonY * ButtonCountX;
            string label = devices[currentDevice].ButtonName[currentProfileMode, buttonId];

            await ble.NotifyStateAsync(
                CrkProtocol.ButtonLabel(currentProfileMode, buttonId, label));
            Console.WriteLine("ラベル送信 {0}/{1}: {2}", currentProfileMode, buttonId, label);
        }

        private void Profiles_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (NotSelected) return;
            var behaviour = GetBehaviour(Profiles.SelectedIndex);
            devices[currentDevice].Behaviours[currentProfileMode, selectedButtonX + selectedButtonY * 4] = behaviour;
            updateSettingUI(behaviour);
        }

        private BehaviourBase GetBehaviour(int index)
        {
            var behaviour = devices[currentDevice].Behaviours[currentProfileMode, selectedButtonX + selectedButtonY * 4];
            switch (index)
            {
                case 1://InputHotKey
                    return behaviour != null && (behaviour is InputHotKey) ? behaviour : new InputHotKey();
                case 2:
                    return behaviour != null && behaviour is PlaySound ? behaviour : new PlaySound();
            }
            return null;
        }

        private void setUISelectionFromBehaviour(BehaviourBase behaviour)
        {
            if (behaviour is null)
                Profiles.SelectedIndex = 0;
            else if (behaviour is InputHotKey)
                Profiles.SelectedIndex = 1;
            else if (behaviour is PlaySound)
                Profiles.SelectedIndex = 2;
            updateSettingUI(behaviour);
        }

        private void updateSettingUI(BehaviourBase behaviour)
        {
            BehaviourContext.Children.Clear();
            behaviour?.DeploySettingUI(BehaviourContext);
        }

        private void TaskbarIcon_TrayMouseDoubleClick(object sender, RoutedEventArgs e)
        {
            Show();
        }

        private async void StartBle()
        {
            ble.Log += (s, message) => Console.WriteLine("[BLE] {0}", message);
            ble.ButtonEvent += (s, e) =>
                Dispatcher.Invoke(() => HandleButton(e.Profile, e.ButtonId, e.Pressed));
            ble.ProfileChangeRequested += (s, profile) =>
                Dispatcher.Invoke(() => HandleProfileChange(profile));

            stuckKeyWatchdog = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            stuckKeyWatchdog.Tick += StuckKeyWatchdog_Tick;
            stuckKeyWatchdog.Start();

            await ble.StartAsync(BuildInfoPayload());
        }

        /// <summary>
        /// Info characteristic が返す値。
        ///   [0]     プロトコルバージョン
        ///   [1]     プロファイル数
        ///   [2..]   プロファイルごとに (cols, rows)
        ///   [残り]  PC 名 (UTF-8)
        /// </summary>
        private static byte[] BuildInfoPayload()
        {
            var payload = new List<byte>
            {
                CrkProtocol.ProtocolVersion,
                DeviceProperty.ProfileCount,
            };
            for (int i = 0; i < DeviceProperty.ProfileCount; i++)
            {
                //TODO Phase 6: プロファイルごとの実際のグリッドサイズを返す
                payload.Add(DeviceProperty.DefaultCols);
                payload.Add(DeviceProperty.DefaultRows);
            }
            payload.AddRange(Encoding.UTF8.GetBytes(Environment.MachineName));
            return payload.ToArray();
        }

        /// <summary>スマホから届いたボタンイベントを Behaviour に流す。UI スレッドで呼ぶこと。</summary>
        private void HandleButton(int profile, int buttonId, bool pressed)
        {
            if (currentDevice < 0 || currentDevice >= devices.Count) return;
            if (profile < 0 || profile >= DeviceProperty.ProfileCount) return;
            if (buttonId < 0 || buttonId >= DeviceProperty.ButtonsPerProfile) return;

            var key = (profile, buttonId);

            if (pressed)
            {
                // 押しっぱなし中に届く press はキープアライブ。
                // 押下の継続を知らせるだけなので、時刻の更新だけ行う。
                if (pressedButtons.TryGetValue(key, out var already))
                {
                    pressedButtons[key] = (DateTime.UtcNow, already.Behaviour);
                    return;
                }

                var behaviour = devices[currentDevice].Behaviours[profile, buttonId];
                if (behaviour == null)
                {
                    Console.WriteLine("Button {0}/{1}: Behaviour 未設定", profile, buttonId);
                    return;
                }
                pressedButtons[key] = (DateTime.UtcNow, behaviour);
                behaviour.OnButtonPressed();
            }
            else
            {
                // press 時に覚えた Behaviour を解放する。
                // 既にウォッチドッグが解除済みなら何もしない。
                if (pressedButtons.TryGetValue(key, out var entry))
                {
                    pressedButtons.Remove(key);
                    entry.Behaviour.OnButtonReleased();
                }
            }
        }

        private void HandleProfileChange(int profile)
        {
            if (profile < 0 || profile >= DeviceProperty.ProfileCount) return;

            // press 中に切り替わると release が別プロファイルに飛んでしまうので、
            // 先に押しっぱなしを解除しておく。
            ReleaseAllPressed();

            currentProfileMode = profile;
            LoadProfile();
        }

        private void StuckKeyWatchdog_Tick(object sender, EventArgs e)
        {
            if (pressedButtons.Count == 0) return;

            var now = DateTime.UtcNow;
            var stuck = pressedButtons
                .Where(entry => now - entry.Value.At > StuckKeyTimeout)
                .ToList();

            foreach (var entry in stuck)
            {
                Console.WriteLine("Watchdog: {0}/{1} の release が届かないため強制解除",
                    entry.Key.Profile, entry.Key.ButtonId);
                pressedButtons.Remove(entry.Key);
                entry.Value.Behaviour.OnButtonReleased();
            }
        }

        private void ReleaseAllPressed()
        {
            foreach (var entry in pressedButtons.Values.ToList())
                entry.Behaviour.OnButtonReleased();
            pressedButtons.Clear();
        }
    }
}