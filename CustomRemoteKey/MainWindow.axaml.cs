using CustomRemoteKey.Behaviours;
using CustomRemoteKey.Behaviours.Views;
using CustomRemoteKey.Ble;
using CustomRemoteKey.Model;
using CustomRemoteKey.Native;
using CustomRemoteKey.Scripting;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using CustomRemoteKey.Ui;

namespace CustomRemoteKey
{
    /// <summary>
    /// MainWindow.xaml の相互作用ロジック
    /// </summary>
    public partial class MainWindow : Window, IScriptHost
    {
        public static MainWindow Instance { get; private set; }

        readonly BlePeripheral ble = new BlePeripheral();

        /// <summary>ペアリング画面 (AddDevice) から使う。</summary>
        internal BlePeripheral Ble => ble;

        AppConfig config;
        DeviceConfig currentDevice;
        int currentProfileMode = 0;
        int selectedButtonId = -1;

        bool NotSelected => selectedButtonId < 0;

        internal bool IsInHotKeySetting = false;

        /// <summary>キー設定中の View。グローバルフックが拾ったキーをここへ流す。</summary>
        internal HotKeyBehaviourView ActiveHotKeyView { get; set; }

        ProfileConfig CurrentProfile =>
            currentDevice != null && currentProfileMode < currentDevice.Profiles.Count
                ? currentDevice.Profiles[currentProfileMode]
                : null;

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
        //
        // Phase 6d: **キーにデバイスも含める。** 2 台が同じ面の同じボタンを押すと、
        // デバイスを見ないキーでは衝突して片方の release がもう片方を解放してしまう。
        readonly Dictionary<(Guid Device, int Profile, int ButtonId), (DateTime At, ButtonBehaviour Behaviour)> pressedButtons =
            new Dictionary<(Guid, int, int), (DateTime, ButtonBehaviour)>();
        DispatcherTimer stuckKeyWatchdog;

        // 編集のたびに書き込むと重いので、少し待ってからまとめて保存する
        DispatcherTimer saveDebounce;

        readonly KeyboardHook hook;

        public MainWindow()
        {
            InitializeComponent();

            this.Hide();
#if DEBUG
            this.Show();
#endif
            Instance = this;

            if (ConfigStore.MarkRunningAndCheckPreviousCrash())
            {
                Console.WriteLine("前回は正常に終了していません。Windows が古い BLE の登録を"
                    + "1分ほど保持するため、スマホから繋がらない場合は少し待ってからお試しください。");
            }

            // **設定を読むより先にプラグインを読む** (Phase 10a)。
            // プラグインはスクリプトに API を足すので、スクリプトを組む
            // PrecompileScripts より前に揃っていなければならない。
            Plugins.PluginLoader.LoadAll();

            config = ConfigStore.Load();
            currentDevice = config.Devices[0];

            // スクリプトから面の切り替えや音量に届く経路 (Phase 8)。
            // 設定を読んだ直後に繋いでおかないと、先にボタンが押されたときに
            // crk.Profile() が黙って何もしないことになる。
            ScriptHost.Host = this;

            // **保存済みの設定をここで配る** (Phase 10c)。忘れると、
            // 設定画面を開くまでプラグインの設定が効かないことになる。
            Plugins.PluginSettingsStore.ApplyAll(config);

            PrecompileScripts();

            BuildProfileButtons();
            BuildBehaviourModeList();
            BuildDeviceMenu();

            SelectDevice.Content = currentDevice.Name;
            // 起動時は SwitchDevice を通らないので、ここでも選択肢を作る
            BuildGridSizeOptions();
            LoadProfile();

            hook = new KeyboardHook();
            hook.KeyDownEvent += Hook_KeyDownEvent;
            hook.KeyUpEvent += Hook_KeyUpEvent;
            hook.Hook();

            Activated += (s, e) => { if (!hook.IsHooking) hook.Hook(); };
            Deactivated += (s, e) => { if (hook.IsHooking) hook.Unhook(); };

            saveDebounce = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            saveDebounce.Tick += (s, e) => { saveDebounce.Stop(); SaveConfig(); };

            StartBle();
        }

        // ------------------------------------------------------------------
        // UI 構築
        // ------------------------------------------------------------------

        void BuildProfileButtons()
        {
            var profile = CurrentProfile;
            Buttons.Children.Clear();
            Buttons.ColumnDefinitions.Clear();
            Buttons.RowDefinitions.Clear();

            for (int i = 0; i < profile.Cols; i++)
                Buttons.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < profile.Rows; i++)
                Buttons.RowDefinitions.Add(new RowDefinition());

            for (int id = 0; id < profile.ButtonCount; id++)
            {
                var but = new Button
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,

                    // **Avalonia は中身を中央に置かない。** WPF の Button は
                    // 既定で中央だったので、指定しないとラベルが左上に寄る。
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,

                    Margin = new Thickness(10),
                    Tag = id,
                };
                Grid.SetColumn(but, id % profile.Cols);
                Grid.SetRow(but, id / profile.Cols);
                but.Click += ControlButton_Click;
                Buttons.Children.Add(but);
            }
        }

        void BuildBehaviourModeList()
        {
            Profiles.Items.Clear();
            Profiles.Items.Add(new ComboBoxItem { Content = "なし" });
            foreach (var entry in BehaviourRegistry.ButtonBehaviours)
                Profiles.Items.Add(new ComboBoxItem { Content = entry.DisplayName });
            Profiles.SelectedIndex = 0;
        }

        void BuildDeviceMenu()
        {
            // ペアリング後にも組み直すので、Click の購読は初回だけ行う
            if (SelectDevice.ContextMenu == null)
            {
                SelectDevice.ContextMenu = new ContextMenu();
                // 開くたびに組み直す。チェックの位置や削除の一覧が常に最新になる。
                // (項目の Click ハンドラの中から組み直すと、自分が乗っている
                //  コレクションを消すことになるので、開く側でやる)
                SelectDevice.Click += (s, e) =>
                {
                    BuildDeviceMenu();
                    // Avalonia の ContextMenu に IsOpen は無い。開くのは Open()。
                    SelectDevice.ContextMenu.Open(SelectDevice);
                };
            }
            SelectDevice.ContextMenu.Items.Clear();

            var add = new MenuItem { Header = "デバイスの追加" };
            // Avalonia の ShowDialog は非同期。閉じるのを待つ必要は無いので投げっぱなし。
            add.Click += (s, e) => _ = new AddDevice().ShowDialog(this);
            SelectDevice.ContextMenu.Items.Add(add);
            SelectDevice.ContextMenu.Items.Add(new Separator());

            foreach (var device in config.Devices)
                AddDeviceMenuItem(device);

            // 削除は誤爆すると再ペアリングになるので、一段奥に置く。
            SelectDevice.ContextMenu.Items.Add(new Separator());
            var remove = new MenuItem { Header = "登録の削除" };
            foreach (var device in config.Devices)
            {
                var target = device;
                var entry = new MenuItem { Header = device.Name };
                entry.Click += (s, e) => _ = RemoveDevice(target);
                remove.Items.Add(entry);
            }
            SelectDevice.ContextMenu.Items.Add(remove);
        }

        void AddDeviceMenuItem(DeviceConfig device)
        {
            var item = new MenuItem
            {
                Header = device.Name,
                // WPF の IsCheckable に当たるのが ToggleType。
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = device == currentDevice,
            };
            item.Click += (s, e) => SwitchDevice(device);
            SelectDevice.ContextMenu.Items.Add(item);
        }

        /// <summary>
        /// ペアリング済みデバイスの登録を消す。
        /// 割り当てたボタンの設定ごと消えるので、必ず確認を取る。
        /// </summary>
        async Task RemoveDevice(DeviceConfig device)
        {
            // Phase 9b: Avalonia に MessageBox は無いので自前のダイアログ。
            // **待っている間も UI は動く**ので、待った後の状態を前提にしない。
            bool ok = await ConfirmDialog.ShowAsync(this, "登録の削除",
                string.Format(
                    "「{0}」の登録を削除します。\n\n"
                    + "このデバイスに割り当てたボタンの設定も一緒に消えます。\n"
                    + "もう一度使うには、スマホ側からペアリングし直す必要があります。",
                    device.Name));
            if (!ok) return;

            // 待っている間に他の経路で消えていたら、もう何もしない。
            if (!config.Devices.Contains(device)) return;

            config.Devices.Remove(device);

            // 繋ぎっぱなしのスマホがそのまま操作を続けられないよう、その場で打ち切る。
            ble.RevokeSessions(device.Id);

            // 設定は「1台以上ある」前提で組んであるので、空にはしない。
            if (config.Devices.Count == 0)
                config.Devices.Add(DeviceConfig.CreateDefault("スマートフォン"));

            if (currentDevice == device)
                SwitchDevice(config.Devices[0]);

            // ここでメニューは組み直さない。今まさにその項目の Click の中にいるので、
            // 自分が乗っているコレクションを消すことになる。メニューは次に開くときに
            // 組み直される。

            // 削除は失いたくない操作なので、デバウンスを待たずに書き込む
            saveDebounce.Stop();
            SaveConfig();
            Console.WriteLine("デバイスを削除しました: {0} ({1})", device.Name, device.Id);
        }

        /// <summary>
        /// デバイスIDから PairingKey を取り出す (Phase 5c のセッション鍵の導出元)。
        /// BLE のスレッドから呼ばれるので、設定の読み取りは UI スレッドへ寄せる。
        /// </summary>
        byte[] ResolvePairingKey(Guid deviceId)
        {
            return Dispatcher.UIThread.Invoke(() =>
            {
                var device = FindDevice(deviceId);
                if (device == null || string.IsNullOrEmpty(device.PairingKey)) return null;

                try
                {
                    return Convert.FromBase64String(device.PairingKey);
                }
                catch (FormatException)
                {
                    Console.WriteLine("[BLE] PairingKey が壊れています: {0}", device.Name);
                    return null;
                }
            });
        }

        DeviceConfig FindDevice(Guid deviceId)
        {
            foreach (var device in config.Devices)
            {
                if (device.Id == deviceId) return device;
            }
            return null;
        }

        /// <summary>
        /// ペアリングが成立したデバイスを設定に取り込む。AddDevice から呼ばれる。
        ///
        /// 初回起動時に置かれる未ペアリングのプレースホルダが 1 台だけ残っている場合は、
        /// 新しく足さずにそれを昇格させる。別デバイスとして足してしまうと、
        /// ペアリング前に設定したボタンが行き場を失うため。
        /// </summary>
        internal void RegisterPairedDevice(Guid id, string name, string bleAddress, string pairingKey)
        {
            var target = config.Devices.Count == 1 && string.IsNullOrEmpty(config.Devices[0].PairingKey)
                ? config.Devices[0]
                : null;

            if (target == null)
            {
                target = DeviceConfig.CreateDefault(name);
                config.Devices.Add(target);
            }

            target.Id = id;
            target.Name = name;
            target.BleAddress = bleAddress;
            target.PairingKey = pairingKey;

            BuildDeviceMenu();
            SwitchDevice(target);

            // ペアリング結果は失いたくないので、デバウンスを待たずに書き込む
            saveDebounce.Stop();
            SaveConfig();
        }

        void SwitchDevice(DeviceConfig device)
        {
            // Phase 6d より前はここで押しっぱなしを解除していた。UI の選択で
            // 入力の解決先が変わっていたため。今は入力を送信元で解決するので、
            // 編集対象を変えても他のスマホが握っているキーには触らない。
            currentDevice = device;
            currentProfileMode = 0;
            selectedButtonId = -1;
            SelectDevice.Content = device.Name;
            BuildGridSizeOptions();
            BuildProfileButtons();
            LoadProfile();
        }

        // ------------------------------------------------------------------
        // Phase 6b: グリッドサイズの変更
        // ------------------------------------------------------------------

        /// <summary>
        /// 選択肢を組み直している間は true。ComboBox に値を入れると
        /// SelectionChanged が飛ぶので、それを設定変更と取り違えないため。
        /// </summary>
        bool suppressGridEvents;

        /// <summary>
        /// 列数・行数の選択肢を、そのデバイスの上限に合わせて作り直す。
        /// タブレットモードを切り替えたときにも呼ぶ。
        /// </summary>
        void BuildGridSizeOptions()
        {
            if (currentDevice == null) return;

            suppressGridEvents = true;
            try
            {
                LargeGridCheck.IsChecked = currentDevice.LargeGrid;

                Fill(GridCols, DefaultLayout.MinCols, currentDevice.MaxCols, CurrentProfile.Cols);
                Fill(GridRows, DefaultLayout.MinRows, currentDevice.MaxRows, CurrentProfile.Rows);
                Fill(SliderCountBox, 0, DefaultLayout.MaxSliders, CurrentProfile.SliderCount);
            }
            finally
            {
                suppressGridEvents = false;
            }

            BuildSliderRows();

            static void Fill(ComboBox box, int min, int max, int current)
            {
                box.Items.Clear();
                for (int v = min; v <= max; v++) box.Items.Add(v);
                box.SelectedItem = Math.Clamp(current, min, max);
            }
        }

        private void GridSize_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (suppressGridEvents || currentDevice == null) return;
            if (GridCols.SelectedItem is not int cols) return;
            if (GridRows.SelectedItem is not int rows) return;

            var profile = CurrentProfile;
            if (profile.Cols == cols && profile.Rows == rows) return;

            profile.Cols = cols;
            profile.Rows = rows;
            // 変えた面だけ送り直す。全面を送ると 10×10 では数秒かかる。
            ApplyGridChange(currentProfileMode,
                string.Format("グリッドを {0}×{1} にしました (プロファイル {2})",
                              cols, rows, currentProfileMode + 1));
        }

        // ------------------------------------------------------------------
        // Phase 6c: スライダーの定義
        // ------------------------------------------------------------------

        /// <summary>
        /// 本数ぶんのラベル欄とモード欄を組み直す。
        /// 定義は本数を減らしても残るので、増やし直すと前の内容が戻る。
        /// </summary>
        void BuildSliderRows()
        {
            SliderRows.Children.Clear();
            if (currentDevice == null) return;

            var profile = CurrentProfile;
            for (int i = 0; i < profile.SliderCount && i < profile.Sliders.Count; i++)
            {
                int sliderId = i;
                var def = profile.Sliders[sliderId];

                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var label = new TextBox { Text = def.Label ?? "", Margin = new Thickness(0, 0, 6, 0) };
                label.TextChanged += (s, e) =>
                {
                    def.Label = label.Text;
                    MarkConfigDirty();
                };
                // ボタン名と同じで、Enter でその場でスマホへ反映できる
                label.KeyDown += (s, e) =>
                {
                    if (e.Key != Key.Enter) return;
                    e.Handled = true;
                    PushSliderDef(sliderId);
                };
                Grid.SetColumn(label, 0);
                row.Children.Add(label);

                var mode = new ComboBox { Width = 80 };
                mode.Items.Add("絶対");
                mode.Items.Add("相対");
                mode.SelectedIndex = def.Mode == SliderMode.Relative ? 1 : 0;
                mode.SelectionChanged += (s, e) =>
                {
                    if (suppressGridEvents) return;
                    def.Mode = mode.SelectedIndex == 1 ? SliderMode.Relative : SliderMode.Absolute;
                    PushSliderDef(sliderId);
                    saveDebounce.Stop();
                    SaveConfig();
                };
                Grid.SetColumn(mode, 1);
                row.Children.Add(mode);

                // Phase 6e: 動作の割り当て。今はパラメータを持つ動作が無いので
                // 種類を選ぶだけでよく、ボタンのような設定 View は要らない。
                var behaviour = new ComboBox { Margin = new Thickness(0, 2, 0, 0) };
                behaviour.Items.Add("動作なし");
                foreach (var entry in BehaviourRegistry.SliderBehaviours)
                    behaviour.Items.Add(entry.DisplayName);
                behaviour.SelectedIndex = BehaviourRegistry.SliderIndexOf(def.Behaviour);
                behaviour.SelectionChanged += (s, e) =>
                {
                    if (suppressGridEvents) return;

                    var entry = BehaviourRegistry.SliderFromIndex(behaviour.SelectedIndex);
                    def.Behaviour = entry?.Create();

                    // 向いていない種類に割り当てても止めはしない (スクロールを
                    // 絶対値に、など)。ただし黙って効かないと分からないので言う。
                    if (entry != null && entry.PreferredMode != def.Mode)
                        Console.WriteLine(
                            "スライダー {0} は{1}向けの動作です (今は{2}なので効きません)",
                            entry.DisplayName,
                            entry.PreferredMode == SliderMode.Relative ? "相対" : "絶対",
                            def.Mode == SliderMode.Relative ? "相対" : "絶対");

                    saveDebounce.Stop();
                    SaveConfig();
                    Console.WriteLine("スライダー {0} の動作: {1}",
                        sliderId + 1, entry?.DisplayName ?? "なし");
                };

                SliderRows.Children.Add(new TextBlock { Text = string.Format("スライダー {0}", sliderId + 1) });
                SliderRows.Children.Add(row);
                SliderRows.Children.Add(behaviour);
            }
        }

        /// <summary>1本ぶんの定義をスマホへ送る。</summary>
        void PushSliderDef(int sliderId)
        {
            var def = CurrentProfile.SliderAt(sliderId);
            if (def == null) return;

            bool truncated;
            var frame = CrkProtocol.SliderDef(currentProfileMode, sliderId, (byte)def.Mode,
                                              def.Label ?? "", LabelBudget(currentDevice.Id), out truncated);
            // 編集しているデバイス宛。繋がっていなければ何も起きない。
            _ = ble.NotifyStateAsync(frame, currentDevice.Id);
            Console.WriteLine("スライダー定義を送信 {0}/{1}: {2} ({3}){4}",
                currentProfileMode, sliderId, def.Label,
                def.Mode == SliderMode.Relative ? "相対" : "絶対",
                truncated ? " (切り詰め)" : "");
        }

        private void SliderCount_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (suppressGridEvents || currentDevice == null) return;
            if (SliderCountBox.SelectedItem is not int count) return;

            var profile = CurrentProfile;
            if (profile.SliderCount == count) return;

            profile.SliderCount = count;
            BuildSliderRows();

            // 本数は 0x10 に載るので、その面のレイアウトを送り直す
            ApplyGridChange(currentProfileMode,
                string.Format("スライダーを {0} 本にしました (プロファイル {1})",
                              count, currentProfileMode + 1));
        }

        /// <summary>スマホでスライダーが動かされたとき。動作の実行は Phase 6e。</summary>
        private void HandleSlider(Ble.SliderEventArgs e)
        {
            // Phase 6d: UI で選んでいるデバイスではなく、**送ってきたデバイス**で解決する。
            var device = FindDevice(e.DeviceId);
            if (device == null)
            {
                Console.WriteLine("Slider: 未登録のデバイスからの操作 {0}", e.DeviceId);
                return;
            }
            if (e.Profile < 0 || e.Profile >= device.Profiles.Count) return;

            var def = device.Profiles[e.Profile].SliderAt(e.SliderId);
            if (def == null)
            {
                Console.WriteLine("Slider {0}/{1}: 未定義 ({2})", e.Profile, e.SliderId, device.Name);
                return;
            }

            // 送られてきた種類と定義が食い違っていたら捨てる。スマホ側が古い定義の
            // まま動かしている状態なので、そのまま動作させると別の意味になる。
            bool wantDelta = def.Mode == SliderMode.Relative;
            if (wantDelta != e.IsDelta)
            {
                Console.WriteLine("Slider {0}/{1}: 種類が食い違っています (定義={2} 受信={3})",
                    e.Profile, e.SliderId, wantDelta ? "相対" : "絶対", e.IsDelta ? "相対" : "絶対");
                return;
            }

            if (def.Behaviour == null)
            {
                // 動作が未設定。ログだけ出す (6c までの挙動)。
                if (e.IsDelta)
                    Console.WriteLine("Slider {0} {1}/{2} 相対: {3:+#;-#;0} (動作なし)",
                        device.Name, e.Profile, e.SliderId, e.DeltaValue);
                else
                    Console.WriteLine("Slider {0} {1}/{2} 絶対: {3} (動作なし)",
                        device.Name, e.Profile, e.SliderId, e.Value);
                return;
            }

            if (e.IsDelta) def.Behaviour.OnDelta(e.DeltaValue);
            else def.Behaviour.OnAbsolute(e.Value);

            // 絶対値スライダーを自分で動かしたぶんは、ポーリングが拾って
            // 送り返さないようにする。**送り返すとスマホのツマミが
            // 指の動きと競り合う。**
            if (!e.IsDelta) lastVolumeSent[e.DeviceId] = e.Value;
        }

        private void LargeGrid_Changed(object sender, RoutedEventArgs e)
        {
            // BuildGridSizeOptions がチェックを入れ直すときにも飛んでくる。
            // それを設定変更と取り違えない。
            if (suppressGridEvents || currentDevice == null) return;

            bool enabled = LargeGridCheck.IsChecked == true;
            if (enabled == currentDevice.LargeGrid) return;
            currentDevice.LargeGrid = enabled;

            // 無効に戻すと上限を超えた面が縮む。**割り当ては座標で持っているので
            // 消えない** (schema v2)。もう一度有効にすれば戻ってくる。
            currentDevice.EnsureProfiles();

            BuildGridSizeOptions();

            // 上限を下げると複数の面が同時に縮みうるので、こちらは全面を送り直す。
            ApplyGridChange(-1,
                string.Format("タブレットモードを{0}にしました (上限 {1}×{2})",
                              enabled ? "有効" : "無効",
                              currentDevice.MaxCols, currentDevice.MaxRows));
        }

        /// <summary>
        /// グリッドの形が変わったときの後始末。
        ///
        /// **押下中のボタンを必ず解除する。** buttonId は row*cols+col なので、
        /// 列数が変わった瞬間に押下と解放が別のボタンを指しうる。放っておくと
        /// キーが押しっぱなしで残る。
        /// </summary>
        void ApplyGridChange(int onlyProfile, string message)
        {
            // 形が変わるのはこのデバイスだけなので、解除もこのデバイスに限る。
            ReleaseAllPressed(currentDevice.Id);

            selectedButtonId = -1;
            BuildProfileButtons();
            LoadProfile();

            // スマホに新しい形を伝える。これが遅れるほど、
            // スマホが古い列数で押下を送ってくる窓が開く。
            SendLayout(currentDevice.Id, onlyProfile);

            saveDebounce.Stop();
            SaveConfig();
            Console.WriteLine(message);
        }

        Button GetControlButton(int buttonId) =>
            Buttons.Children.OfType<Button>().FirstOrDefault(b => (int)b.Tag == buttonId);

        void ControlButton_Click(object sender, RoutedEventArgs e)
        {
            var button = (Button)sender;
            // Avalonia は Style を差し替えるのではなくクラスで着せ替える。
            // Fluent の "accent" が WPF の AccentButtonStyle に当たる。
            foreach (Button b in Buttons.Children)
                b.Classes.Remove("accent");
            button.Classes.Add("accent");

            selectedButtonId = (int)button.Tag;

            var config = CurrentProfile.Find(selectedButtonId);
            ProfName.Text = config?.Label ?? "";
            Profiles.SelectedIndex = BehaviourRegistry.IndexOf(config?.Behaviour);
            UpdateSettingUI(config?.Behaviour);
        }

        void LoadProfile()
        {
            var profile = CurrentProfile;
            for (int id = 0; id < profile.ButtonCount; id++)
            {
                var button = GetControlButton(id);
                // 未割り当てのボタンは空表示。座標で引くので列数を変えてもずれない。
                if (button != null) button.Content = profile.Find(id)?.Label ?? "";
            }

            if (NotSelected) return;
            var config = profile.Find(selectedButtonId);
            ProfName.Text = config?.Label ?? "";
            Profiles.SelectedIndex = BehaviourRegistry.IndexOf(config?.Behaviour);
            UpdateSettingUI(config?.Behaviour);
        }

        void UpdateSettingUI(ButtonBehaviour behaviour)
        {
            BehaviourContext.Children.Clear();
            ActiveHotKeyView = null;
            BehaviourRegistry.CreateView(behaviour)?.Build(BehaviourContext);
        }

        // ------------------------------------------------------------------
        // 設定の編集
        // ------------------------------------------------------------------

        /// <summary>
        /// PC の UI で面を選んだとき。
        ///
        /// Phase 6d: **これは既定では「編集する面」を変えるだけで、スマホには
        /// 何も起きない。** なので <see cref="DeviceConfig.ActiveProfile"/> は
        /// 動かさない。動かすと「スマホが今出している面」についての PC の認識が
        /// 実際とずれ、6e で現在値 (0x15) を返すときに違う面のスライダー宛に
        /// 送ってしまう。
        ///
        /// Phase 6f: 「スマホも追従」が ON のときだけ、スマホにも同じ面へ
        /// 移ってもらう (0x13)。このときは PC の認識も一緒に動かす。
        /// </summary>
        private void OnProfileButtonClicked(object sender, RoutedEventArgs e)
        {
            if (currentDevice == null) return;

            int profile = Grid.GetColumn((Button)sender);
            SelectProfileInUi(profile);

            if (PhoneFollowCheck.IsChecked == true) PushProfileToPhone(profile);
        }

        /// <summary>
        /// 「スマホも追従」を切り替えたとき。
        ///
        /// **ON にした時点で 1 回送る。** そうしないと次に面を押すまで
        /// PC の認識とスマホの表示が揃わないままになり、その間 0x15 が
        /// 違う面へ飛ぶ。OFF にするときは何も送らない (今の面のままで良い)。
        /// </summary>
        private void PhoneFollow_Changed(object sender, RoutedEventArgs e)
        {
            if (PhoneFollowCheck.IsChecked == true) PushProfileToPhone(currentProfileMode);
        }

        /// <summary>
        /// スマホに面を切り替えてもらう (0x13)。
        ///
        /// 送るのは**今 UI で編集しているデバイスにだけ**。6c/6d で踏んだとおり、
        /// 繋がっている全員に流すと関係のないスマホの画面まで動く。
        /// </summary>
        void PushProfileToPhone(int profile)
        {
            if (currentDevice == null) return;
            if (profile < 0 || profile >= currentDevice.Profiles.Count) return;

            // 押しっぱなしのまま面が変わると release が別の面へ飛ぶ。
            // スマホ側でも release するが、PC 側の台帳もここで畳んでおく。
            ReleaseAllPressed(currentDevice.Id);

            currentDevice.ActiveProfile = profile;

            _ = ble.NotifyStateAsync(CrkProtocol.ProfileChanged(profile), currentDevice.Id);
            Console.WriteLine("スマホに面の切り替えを通知: {0} -> {1}", currentDevice.Name, profile + 1);
        }

        /// <summary>UI の表示を指定の面に切り替える。入力の解決には影響しない。</summary>
        void SelectProfileInUi(int profile)
        {
            if (profile < 0 || profile >= currentDevice.Profiles.Count) return;

            currentProfileMode = profile;
            BuildGridSizeOptions();
            selectedButtonId = -1;
            BuildProfileButtons();
            LoadProfile();
        }

        private void Profiles_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (NotSelected) return;

            // 動作を割り当てる = ここで初めて実体が要る
            var config = CurrentProfile.GetOrCreate(selectedButtonId);
            if (config == null) return;

            var entry = BehaviourRegistry.FromIndex(Profiles.SelectedIndex);
            if (entry == null)
            {
                ReleaseBehaviour(config.Behaviour);
                config.Behaviour = null;
            }
            else if (config.Behaviour == null || config.Behaviour.Kind != entry.Kind)
            {
                ReleaseBehaviour(config.Behaviour);
                config.Behaviour = entry.Create();
            }

            UpdateSettingUI(config.Behaviour);
            MarkConfigDirty();
        }

        /// <summary>
        /// 差し替えで捨てる Behaviour の後始末 (Phase 7)。
        ///
        /// **音声再生は捨てっぱなしにできない。** WinRT の MediaPlayer を
        /// 抱えており、割り当てを変えるたびに残ると音声のグラフが積み上がる。
        /// ホットキーの方も押しっぱなしの解除を兼ねる。
        /// </summary>
        static void ReleaseBehaviour(ButtonBehaviour behaviour)
        {
            if (behaviour is IDisposable disposable) disposable.Dispose();
        }

        private void ProfName_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (NotSelected) return;

            var config = CurrentProfile.GetOrCreate(selectedButtonId);
            if (config == null) return;

            config.Label = ((TextBox)sender).Text;
            var button = GetControlButton(selectedButtonId);
            if (button != null) button.Content = config.Label;
            MarkConfigDirty();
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
            if (NotSelected) return;

            string label = CurrentProfile.Find(selectedButtonId)?.Label ?? "";
            bool truncated;
            var frame = CrkProtocol.ButtonLabel(currentProfileMode, selectedButtonId, label,
                                                LabelBudget(currentDevice.Id), out truncated);
            // 編集しているデバイス宛。
            await ble.NotifyStateAsync(frame, currentDevice.Id);
            Console.WriteLine("ラベル送信 {0}/{1}: {2}{3}", currentProfileMode, selectedButtonId, label,
                              truncated ? " (切り詰め)" : "");
        }

        internal void MarkConfigDirty()
        {
            saveDebounce.Stop();
            saveDebounce.Start();
        }

        /// <summary>
        /// プラグインの設定画面を開く (Phase 10c)。
        /// **開くたびに組み直す。** プラグインが出す項目は
        /// 呼ぶたびに取り直すので、開き直せば最新になる。
        /// </summary>
        void OpenPlugins_Click(object sender, Avalonia.Interactivity.RoutedEventArgs e)
        {
            new Ui.PluginWindow(config, MarkConfigDirty).ShowDialog(this);
        }

        void SaveConfig()
        {
            ConfigStore.Save(config);
            Console.WriteLine("設定を保存しました");
        }

        // ------------------------------------------------------------------
        // キーボードフック (ホットキーの設定用)
        // ------------------------------------------------------------------

        private void Hook_KeyDownEvent(object sender, KeyboardHook.KeyEventArg e)
        {
            e.TrashInput = IsInHotKeySetting;
            if (IsInHotKeySetting)
                ActiveHotKeyView?.ApplyKeyDown(e.KeyCode);
        }

        private void Hook_KeyUpEvent(object sender, KeyboardHook.KeyEventArg e)
        {
            if (!IsInHotKeySetting) return;
            ActiveHotKeyView?.CompleteSetting();
            IsInHotKeySetting = false;
            MarkConfigDirty();
        }

        // ------------------------------------------------------------------
        // BLE
        // ------------------------------------------------------------------

        private async void StartBle()
        {
            ble.Log += (s, message) => Console.WriteLine("[BLE] {0}", message);

            // セッション確立 (Phase 5c) はこれが無いと一切成立しない。
            // 成立しなければ Control も通らないので、必ず StartAsync より先に渡す。
            ble.SetPairingKeyResolver(ResolvePairingKey);
            ble.SessionEstablished += (s, deviceId) => Dispatcher.UIThread.Invoke(() =>
            {
                var device = FindDevice(deviceId);
                Console.WriteLine("[BLE] 認証済みの接続: {0}", device?.Name ?? deviceId.ToString());
            });
            ble.ButtonEvent += (s, e) => Dispatcher.UIThread.Invoke(() => HandleButton(e));
            ble.ProfileChangeRequested += (s, e) => Dispatcher.UIThread.Invoke(() => HandleProfileChange(e));
            // レイアウトはスマホからの明示的な要求にだけ応える。
            // 購読の検知 (ClientSubscribed) では送らない。Phase 5c より前は
            // 取りこぼし対策として両方で送っていたが、購読は認証の前に済むので、
            // それだと未認証の相手にボタン名が渡ってしまう。要求は Control 経由なので
            // 認証を通らないと届かない。接続のたびの二重送信もこれで無くなる。
            // Phase 6d: 要求してきたデバイスの設定を、そのデバイスにだけ返す。
            ble.LayoutRequested += (s, deviceId) => SendLayout(deviceId);
            ble.SliderEvent += (s, e) => Dispatcher.UIThread.Invoke(() => HandleSlider(e));

            stuckKeyWatchdog = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            stuckKeyWatchdog.Tick += StuckKeyWatchdog_Tick;
            stuckKeyWatchdog.Start();

            // Phase 6e: 音量は UI スレッドからだけ触る (COM のアパートメントを
            // またがせないため)。DispatcherTimer なので Tick も UI スレッド。
            volumePoll = new DispatcherTimer { Interval = VolumePollInterval };
            volumePoll.Tick += VolumePoll_Tick;
            volumePoll.Start();

            await ble.StartAsync(BuildInfoPayload());
        }

        /// <summary>
        /// Info characteristic が返す値。
        ///   [0]     プロトコルバージョン
        ///   [1]     プロファイル数 (デバイスに依らない定数)
        ///   [2..]   PC 名 (UTF-8)
        ///
        /// **デバイスごとの値をここに載せてはいけない。** Info は
        /// <see cref="BlePeripheral.StartAsync"/> に一度渡すきりの静的な値で、
        /// しかも**認証より前に**読まれる (スマホは接続 → MTU 交渉 → Info →
        /// HELLO の順に進む)。読んだ相手が誰なのか PC には分かりようがない。
        ///
        /// 6f の検証中に、以前はここにプロファイルごとのグリッドサイズを
        /// 載せていたのが二重に間違っていたと分かった:
        ///   - 起動時に UI で選んでいたデバイスの値が、**繋いできた全員に**返る
        ///   - その後デバイスを選び直しても、グリッドを変えても**更新されない**
        /// 実際、Pixel 7a を選んだ状態で起動して SM-X510 が繋ぐと、
        /// スマホは 4x5 と読んだが SM-X510 の面 1 は 3x2 だった。
        ///
        /// グリッドサイズは 6a 以降 <c>0x10</c> が運ぶ。あちらは認証済みの
        /// 相手に、その相手自身の設定を送っているので正しい。
        /// </summary>
        private byte[] BuildInfoPayload()
        {
            var payload = new List<byte>
            {
                CrkProtocol.ProtocolVersion,
                DefaultLayout.ProfileCount,
            };
            payload.AddRange(Encoding.UTF8.GetBytes(Environment.MachineName));
            return payload.ToArray();
        }

        /// <summary>
        /// 全プロファイルのレイアウトを組み立てる。UI スレッドで呼ぶこと。
        /// 空ラベルは送らずに帯域を節約し、代わりに LayoutBegin で
        /// スマホ側に一旦破棄させる。
        /// </summary>
        /// <param name="target">
        /// 送り先のデバイス (Phase 6d)。**そのデバイス自身の設定を送る。**
        /// UI で選んでいるデバイスとは限らない。
        /// </param>
        /// <param name="onlyProfile">
        /// 送る面。-1 なら全面。グリッドを変えたときは変えた面だけでよく、
        /// 10×10 を埋めると全面の送信に数秒かかるので絞れるようにしてある。
        /// </param>
        void SendLayout(Guid target, int onlyProfile = -1)
        {
            // 設定は UI スレッドで編集されるので、フレームの組み立てだけそちらで行い、
            // 送信は BLE のスレッドで続ける。
            var frames = Dispatcher.UIThread.Invoke(() => BuildLayoutFrames(target, onlyProfile));
            _ = SendLayoutAsync(frames, target);
        }

        private List<byte[]> BuildLayoutFrames(Guid target, int onlyProfile = -1)
        {
            var frames = new List<byte[]>();

            var device = FindDevice(target);
            if (device == null)
            {
                Console.WriteLine("レイアウトの送り先が未登録です: {0}", target);
                return frames;
            }

            int budget = LabelBudget(target);

            for (int p = 0; p < device.Profiles.Count; p++)
            {
                if (onlyProfile >= 0 && p != onlyProfile) continue;

                var profile = device.Profiles[p];
                frames.Add(CrkProtocol.LayoutBegin(p, profile.Cols, profile.Rows, profile.SliderCount));

                // グリッドの中だけを送る。外に出たボタンは設定には残っているが、
                // スマホには存在しないので送っても貼る先が無い。
                for (int id = 0; id < profile.ButtonCount; id++)
                {
                    string label = profile.Find(id)?.Label;
                    if (string.IsNullOrEmpty(label)) continue;

                    bool truncated;
                    frames.Add(CrkProtocol.ButtonLabel(p, id, label, budget, out truncated));
                    if (truncated)
                        Console.WriteLine("ラベルを {0} バイトに切り詰めました: {1}/{2} \"{3}\"",
                                          Math.Max(budget, 0), p, id, label);
                }

                for (int id = 0; id < profile.SliderCount && id < profile.Sliders.Count; id++)
                {
                    var def = profile.Sliders[id];
                    bool sliderTruncated;
                    frames.Add(CrkProtocol.SliderDef(p, id, (byte)def.Mode, def.Label ?? "",
                                                     budget, out sliderTruncated));
                    if (sliderTruncated)
                        Console.WriteLine("スライダーのラベルを切り詰めました: {0}/{1} \"{2}\"",
                                          p, id, def.Label);
                }

                frames.Add(CrkProtocol.LayoutEnd(p));

                // Phase 6e: 音量の現在値をレイアウトの後ろに繋げる。
                //
                // **ポーリングの初回に任せてはいけない。** 認証の直後に tick が
                // 来ると、スマホがまだスライダーを組んでいない時点で 0x15 が着き、
                // 捨てられる。その後は「変化していない」ので二度と送られず、
                // ツマミが実際の音量とずれたまま残る (実機で確認)。
                //
                // ここに混ぜれば LayoutEnd の後ろに並ぶので、スマホが
                // スライダーを組み終わってから届くことが順番として保証される。
                AppendVolumeFrames(frames, device, p);
            }
            return frames;
        }

        /// <summary>
        /// その面の音量スライダーに、今の音量を載せたフレームを足す。
        /// 対象が無ければ何もしない。
        /// </summary>
        void AppendVolumeFrames(List<byte[]> frames, DeviceConfig device, int profileIndex)
        {
            var profile = device.Profiles[profileIndex];

            byte? value = null;
            for (int sliderId = 0; sliderId < profile.SliderCount; sliderId++)
            {
                var def = profile.SliderAt(sliderId);
                if (def?.Behaviour is not VolumeSliderBehaviour) continue;
                if (def.Mode != SliderMode.Absolute) continue;

                if (value == null)
                {
                    float? level = AudioEndpoint.GetMasterVolume();
                    if (level == null) return;
                    value = (byte)Math.Clamp((int)Math.Round(level.Value * 255f), 0, 255);
                }

                frames.Add(CrkProtocol.SliderValue(profileIndex, sliderId, value.Value));
            }

            // 送ったことにしておく。次の tick で同じ値をもう一度送らないため。
            if (value != null) lastVolumeSent[device.Id] = value.Value;
        }

        /// <summary>
        /// ラベルに使えるバイト数 (Phase 6a)。MTU 交渉の結果で変わる。
        ///
        /// 接続が無いときは既定値のまま組む。どのみち送り先が無く、
        /// 次に繋がったときはレイアウトの再送要求で組み直される。
        /// </summary>
        int LabelBudget(Guid target)
        {
            int pdu = ble.PduSizeFor(target);
            if (pdu <= 0) return CrkProtocol.MaxLabelBytes;

            int budget = CrkProtocol.LabelBudget(pdu);
            if (budget < CrkProtocol.MaxLabelBytes)
                Console.WriteLine(
                    "MTU が小さいためラベルを {0} バイトに制限します (MaxPduSize={1}, 必要={2})",
                    Math.Max(budget, 0), pdu, CrkProtocol.PduForFullLabel);
            return budget;
        }

        private async System.Threading.Tasks.Task SendLayoutAsync(List<byte[]> frames, Guid target)
        {
            if (frames.Count == 0) return;

            foreach (var frame in frames)
                await ble.NotifyStateAsync(frame, target);

            Console.WriteLine("レイアウトを送信しました ({0} フレーム, 宛先 {1})",
                frames.Count, FindDevice(target)?.Name ?? target.ToString());
        }

        /// <summary>
        /// スマホから届いたボタンイベントを Behaviour に流す。UI スレッドで呼ぶこと。
        ///
        /// Phase 6d: **UI で選んでいるデバイスではなく、送ってきたデバイスの設定で解決する。**
        /// 6c までは currentDevice を見ていたので、別のスマホのボタンを押すと
        /// 選択中デバイスのキーが OS に飛んでいた。
        /// </summary>
        private void HandleButton(Ble.ButtonEventArgs e)
        {
            var device = FindDevice(e.DeviceId);
            if (device == null)
            {
                Console.WriteLine("Button: 未登録のデバイスからの入力 {0}", e.DeviceId);
                return;
            }

            int profile = e.Profile;
            int buttonId = e.ButtonId;
            bool pressed = e.Pressed;
            if (profile < 0 || profile >= device.Profiles.Count) return;

            var target = device.Profiles[profile].Find(buttonId);
            var key = (e.DeviceId, profile, buttonId);

            if (target == null)
            {
                // 未割り当て。press は無視でよいが、release は
                // 押しっぱなしの後始末が要るので下まで通す。
                if (pressed)
                {
                    Console.WriteLine("Button {0} {1}/{2}: 未割り当て", device.Name, profile, buttonId);
                    return;
                }
            }

            if (pressed)
            {
                // 押しっぱなし中に届く press はキープアライブ。
                // 押下の継続を知らせるだけなので、時刻の更新だけ行う。
                if (pressedButtons.TryGetValue(key, out var already))
                {
                    pressedButtons[key] = (DateTime.UtcNow, already.Behaviour);
                    return;
                }

                if (target.Behaviour == null)
                {
                    Console.WriteLine("Button {0} {1}/{2}: Behaviour 未設定", device.Name, profile, buttonId);
                    return;
                }
                pressedButtons[key] = (DateTime.UtcNow, target.Behaviour);

                // 誰のどのボタンかを添える。スクリプトの crk.Profile() が
                // **押した相手**へ送るために要る (Phase 8)。
                target.Behaviour.OnPressed(new ButtonContext(e.DeviceId, profile, buttonId));
            }
            else
            {
                // press 時に覚えた Behaviour を解放する。
                // 既にウォッチドッグが解除済みなら何もしない。
                if (pressedButtons.TryGetValue(key, out var entry))
                {
                    pressedButtons.Remove(key);
                    entry.Behaviour.OnReleased(new ButtonContext(e.DeviceId, profile, buttonId));
                }
            }
        }

        /// <summary>
        /// スマホが面を切り替えたとき。
        ///
        /// Phase 6d: 面は**デバイスごとの実行時状態**として持つ。6c までは PC が
        /// 1 つしか持っていなかったので、片方のスマホの切り替えでもう片方の扱いと
        /// PC の UI の選択面まで動いていた。
        /// </summary>
        private void HandleProfileChange(Ble.ProfileChangeEventArgs e)
        {
            var device = FindDevice(e.DeviceId);
            if (device == null)
            {
                Console.WriteLine("Profile: 未登録のデバイスからの要求 {0}", e.DeviceId);
                return;
            }
            if (e.Profile < 0 || e.Profile >= device.Profiles.Count) return;

            // press 中に切り替わると release が別プロファイルに飛んでしまうので、
            // 先に押しっぱなしを解除しておく。**このデバイスのぶんだけ。**
            ReleaseAllPressed(e.DeviceId);

            device.ActiveProfile = e.Profile;

            // UI が追従するのは、今編集しているデバイスのときだけ。
            // 別のスマホの操作で編集中の面が動くと、操作を取られたように見える。
            if (device != currentDevice)
            {
                Console.WriteLine("{0} がプロファイル {1} に切り替えました (UI は別デバイスを編集中)",
                    device.Name, e.Profile + 1);
                return;
            }

            SelectProfileInUi(e.Profile);
        }

        // ------------------------------------------------------------------
        // Phase 6e: 音量の現在値をスマホへ返す
        // ------------------------------------------------------------------

        /// <summary>
        /// 音量を見に行く間隔。
        ///
        /// `IAudioEndpointVolumeCallback` で変更通知を受ける方が筋は良いが、
        /// COM のコールバックを UI スレッドへ渡す仕掛けが要る。
        /// **他のアプリが音量を変えたときにツマミを合わせる**のが目的で、
        /// 0.5 秒遅れても困らないので、まずは素直に見に行く。
        /// </summary>
        static readonly TimeSpan VolumePollInterval = TimeSpan.FromMilliseconds(500);

        DispatcherTimer volumePoll;

        /// <summary>
        /// デバイスごとに「最後に送った音量」。
        ///
        /// **デバイスごとに持つ。** 繋いだばかりの相手には送った履歴が無いので
        /// 次の tick で必ず 1 回届き、ツマミが実際の音量に合う。
        /// レイアウト送信に相乗りさせるより、こちらの方が繋ぎ直しに強い。
        /// </summary>
        readonly Dictionary<Guid, int> lastVolumeSent = new Dictionary<Guid, int>();

        private void VolumePoll_Tick(object sender, EventArgs e)
        {
            var connected = ble.AuthenticatedDeviceIds();

            // 切れた相手の履歴は捨てる。次に繋いだとき送り直すため。
            foreach (var stale in lastVolumeSent.Keys.Where(id => !connected.Contains(id)).ToList())
                lastVolumeSent.Remove(stale);

            if (connected.Count == 0) return;

            float? level = AudioEndpoint.GetMasterVolume();
            if (level == null) return;

            byte value = (byte)Math.Clamp((int)Math.Round(level.Value * 255f), 0, 255);

            foreach (var id in connected)
            {
                // **1 ステップ以下の差では送らない。** 0.0〜1.0 を 255 段に
                // 丸めている以上、往復するだけで 1 ずれることがあり、
                // 送り返すとツマミが小刻みに震える。
                int previous;
                if (lastVolumeSent.TryGetValue(id, out previous) && Math.Abs(value - previous) <= 1)
                    continue;

                var device = FindDevice(id);
                if (device == null) continue;

                int profileIndex = device.ActiveProfile;
                if (profileIndex < 0 || profileIndex >= device.Profiles.Count) continue;
                var profile = device.Profiles[profileIndex];

                bool sent = false;
                for (int sliderId = 0; sliderId < profile.SliderCount; sliderId++)
                {
                    var def = profile.SliderAt(sliderId);

                    // 現在値を返すのは絶対値スライダーだけ。相対値のツマミは
                    // 常に中央へ戻るので、値を送る先が無い。
                    if (def?.Behaviour is not VolumeSliderBehaviour) continue;
                    if (def.Mode != SliderMode.Absolute) continue;

                    _ = ble.NotifyStateAsync(
                        CrkProtocol.SliderValue(profileIndex, sliderId, value), id);
                    sent = true;
                }

                if (sent)
                {
                    lastVolumeSent[id] = value;
                    Console.WriteLine("音量の現在値を送信: {0} -> {1}", value, device.Name);
                }
            }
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
                Console.WriteLine("Watchdog: {0} {1}/{2} の release が届かないため強制解除",
                    FindDevice(entry.Key.Device)?.Name ?? "?", entry.Key.Profile, entry.Key.ButtonId);
                pressedButtons.Remove(entry.Key);
                entry.Value.Behaviour.OnReleased(ContextOf(entry.Key));
            }
        }

        /// <summary>
        /// 押しっぱなしを解除する。
        /// </summary>
        /// <param name="onlyDevice">
        /// 指定するとそのデバイスのぶんだけ解除する (Phase 6d)。
        /// null なら全部。他のスマホが握っているキーまで巻き込まないよう、
        /// 原因がデバイスに限られるときは必ず指定すること。
        /// </param>
        private void ReleaseAllPressed(Guid? onlyDevice = null)
        {
            foreach (var entry in pressedButtons.ToList())
            {
                if (onlyDevice.HasValue && entry.Key.Device != onlyDevice.Value) continue;
                pressedButtons.Remove(entry.Key);
                entry.Value.Behaviour.OnReleased(ContextOf(entry.Key));
            }
        }

        static ButtonContext ContextOf((Guid Device, int Profile, int ButtonId) key) =>
            new ButtonContext(key.Device, key.Profile, key.ButtonId);

        // ------------------------------------------------------------------
        // スクリプト (Phase 8)
        // ------------------------------------------------------------------

        /// <summary>
        /// 設定の中のスクリプトを先にコンパイルしておく。
        ///
        /// **押した瞬間にコンパイルさせないため。** Roslyn の初回は
        /// 数百ms〜数秒かかるので、そこを押下の待ち時間にすると
        /// マクロパッドとして使いものにならない。
        ///
        /// 1 つも無ければ何もしない。**スクリプトを使わない人に
        /// Roslyn の初期化を払わせない。**
        /// </summary>
        void PrecompileScripts()
        {
            var scripts = config.Devices
                .SelectMany(device => device.Profiles)
                .SelectMany(profile => profile.Buttons)
                .Select(button => button.Behaviour as ScriptBehaviour)
                .Where(script => script != null)
                .ToList();

            if (scripts.Count == 0) return;

            Console.WriteLine("スクリプト {0} 個を先にコンパイルします", scripts.Count);
            System.Threading.Tasks.Task.Run(async () =>
            {
                ScriptHost.Warmup();
                foreach (var script in scripts)
                {
                    var compiled = await script.EnsureCompiledAsync();
                    if (!compiled.Ok)
                        Console.WriteLine("スクリプトのコンパイルに失敗しました:{0}{1}",
                            Environment.NewLine, compiled.Errors);
                }
                Console.WriteLine("スクリプトのコンパイルが終わりました");
            });
        }

        /// <summary>
        /// 今 UI で編集しているボタン。設定画面の「試しに実行」に渡す。
        /// **実際の押下では使わない。** 押されたときの宛先は
        /// 押してきたデバイスであって、UI で選んでいるデバイスではない
        /// (6c/6d で 2 回踏んだ間違い)。
        /// </summary>
        internal ButtonContext EditingContext()
        {
            if (currentDevice == null || NotSelected) return null;
            return new ButtonContext(currentDevice.Id, currentProfileMode, selectedButtonId);
        }

        /// <summary>
        /// スクリプトからの面の切り替え (<c>crk.Profile</c>)。
        /// 押してきたデバイスにだけ送る。
        /// </summary>
        public void SwitchPhoneProfile(Guid deviceId, int profile)
        {
            // スクリプトは UI スレッドの外を走っている。
            Dispatcher.UIThread.Invoke(() =>
            {
                var device = FindDevice(deviceId);
                if (device == null) return;
                if (profile < 0 || profile >= device.Profiles.Count) return;

                ReleaseAllPressed(deviceId);
                device.ActiveProfile = profile;

                _ = ble.NotifyStateAsync(CrkProtocol.ProfileChanged(profile), deviceId);
                Console.WriteLine("スクリプトから面の切り替え: {0} -> {1}", device.Name, profile + 1);

                // UI が追従するのは、今編集しているデバイスのときだけ。
                if (device == currentDevice) SelectProfileInUi(profile);
            });
        }

        /// <summary>
        /// COM が絡む処理を UI スレッドで走らせる (<c>crk.Volume</c> のため)。
        /// AudioEndpoint は「呼び出しは UI スレッドから」という前提で書いてある。
        /// </summary>
        public T OnUiThread<T>(Func<T> func) => Dispatcher.UIThread.Invoke(func);

        // ------------------------------------------------------------------
        // ウィンドウ
        // ------------------------------------------------------------------

        /// <summary>
        /// 終了処理に入ったか。<b>これが無いと堂々巡りになる。</b>
        ///
        /// Avalonia の <c>Shutdown()</c> はウィンドウを閉じにいくので
        /// <c>Closing</c> がもう一度上がる。そこで <c>Cancel</c> して
        /// また <see cref="ShutdownApp"/> を呼ぶと、
        /// 終了できないまま設定の保存だけを回し続ける
        /// (実測: 閉じるボタン 1 回で 2244 回保存した)。
        /// </summary>
        bool shuttingDown;

        private void Window_Closing(object sender, WindowClosingEventArgs e)
        {
            // 自分の終了処理から閉じられたときは素通しする。
            if (shuttingDown) return;

            e.Cancel = true;
            this.Hide();
#if DEBUG
            ShutdownApp();
#endif
        }

        /// <summary>
        /// 後始末をして本当に終了する。トレイの「閉じる」から呼ばれる。
        /// </summary>
        internal void ShutdownApp()
        {
            if (shuttingDown) return;
            shuttingDown = true;

            saveDebounce?.Stop();
            SaveConfig();
            ConfigStore.ClearRunningMarker();

            stuckKeyWatchdog?.Stop();
            volumePoll?.Stop();
            ReleaseAllPressed();
            ble.Stop();
            hook.Unhook();
            Plugins.PluginLoader.ShutdownAll();

            // Avalonia の終了はライフタイム越し。Application に Shutdown は無い。
            var desktop = Avalonia.Application.Current?.ApplicationLifetime
                as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime;
            desktop?.Shutdown();
        }
    }
}
