using CustomRemoteKey.Behaviours;
using CustomRemoteKey.Behaviours.Views;
using CustomRemoteKey.Ble;
using CustomRemoteKey.Model;
using CustomRemoteKey.Native;
using CustomRemoteKey.Scripting;
using System;
using System.Collections.Generic;
using System.Linq;
using CustomRemoteKey.Runtime;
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

        // アプリ側で捨てた KeyDown の KeyUp も必ず捨てる。Flyout を選択した瞬間に
        // 設定モードが閉じても、Ctrl/Alt/Win の KeyUp だけが OS に漏れないようにする。
        readonly SuppressedKeyTracker suppressedHookKeys = new SuppressedKeyTracker();

        ProfileConfig CurrentProfile =>
            currentDevice != null && currentProfileMode < currentDevice.Profiles.Count
                ? currentDevice.Profiles[currentProfileMode]
                : null;

        readonly RemoteInputController input;
        readonly PhoneStateSynchronizer synchronization;
        readonly RemoteDeviceSession remoteSession;

        // 編集のたびに書き込むと重いので、少し待ってからまとめて保存する
        DispatcherTimer saveDebounce;
        bool configDirty;
        bool checkingShutdown;
        string saveError;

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
            input = new RemoteInputController(FindDevice);
            synchronization = new PhoneStateSynchronizer(ble, FindDevice, AudioEndpoint.GetMasterVolume);
            remoteSession = new RemoteDeviceSession(ble, input, synchronization, ResolvePairingKey);
            input.ProfileChanged += OnRemoteProfileChanged;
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

                if (device.PairingVersion < DeviceConfig.HybridPairingVersion)
                    Console.WriteLine("[BLE] {0} は旧方式 (ECDH のみ) の鍵でペアリングされています。"
                        + "耐量子の方式にするには「デバイスの追加」でペアリングし直し、"
                        + "登録先にこのデバイスを選んでください (ボタンの設定は引き継がれます)。", device.Name);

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

        /// <summary>
        /// ペアリング済みのデバイスの一覧。ペアリング画面の「置き換え先」の選択肢に使う。
        /// </summary>
        internal IReadOnlyList<DeviceConfig> PairedDevices =>
            config.Devices.Where(d => !string.IsNullOrEmpty(d.PairingKey)).ToList();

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
        ///
        /// <paramref name="replaceDeviceId"/> を渡すと、そのデバイスのボタンの設定を引き継いだまま
        /// 鍵だけを差し替える (旧方式の鍵からの移行用、<see cref="PairingRegistration"/> 参照)。
        /// </summary>
        internal void RegisterPairedDevice(Guid id, string name, string bleAddress, string pairingKey,
                                           Guid? replaceDeviceId = null)
        {
            var target = PairingRegistration.Apply(
                config, id, name, bleAddress, pairingKey, replaceDeviceId, out Guid? retired);

            if (retired.HasValue)
            {
                // 旧い鍵で張ったセッションがまだ生きていれば、ここで打ち切る。
                // 鍵は設定から消えたので、次の接続からは旧い鍵では繋がらない。
                ble.RevokeSessions(retired.Value);
                input.ReleaseAll(retired.Value);
                synchronization.InvalidateVolume(retired.Value);
                Console.WriteLine("デバイスの鍵を置き換えました: {0} ({1} → {2})", name, retired.Value, id);
            }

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
        void PushSliderDef(int sliderId) => _ = synchronization.SendSliderDefinitionAsync(currentDevice.Id, currentProfileMode, sliderId);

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
            input.ReleaseAll(currentDevice.Id);

            selectedButtonId = -1;
            BuildProfileButtons();
            LoadProfile();

            // スマホに新しい形を伝える。これが遅れるほど、
            // スマホが古い列数で押下を送ってくる窓が開く。
            _ = synchronization.SendLayoutAsync(currentDevice.Id, onlyProfile);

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
            if (currentDevice != null && input.ChangeProfile(currentDevice.Id, profile, notifyView: false))
                _ = synchronization.SendProfileAsync(currentDevice.Id, profile);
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
        /// 一括同期とは別に、編集中のラベルだけを即時反映する。

        /// </summary>
        private async void ProfName_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || NotSelected) return;
            e.Handled = true;
            await synchronization.SendLabelAsync(currentDevice.Id, currentProfileMode, selectedButtonId);
        }

        internal void MarkConfigDirty()
        {
            configDirty = true;
            saveDebounce?.Stop();
            saveDebounce?.Start();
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

        bool SaveConfig()
        {
            saveDebounce?.Stop();
            configDirty = true;
            var result = ConfigStore.Save(config);
            saveError = result.Error;
            SaveErrorBanner.IsVisible = !result.Success;
            SaveErrorDetail.Text = result.Success ? "" : result.Error;
            if (!result.Success)
            {
                Console.WriteLine("設定の保存に失敗: {0}", result.Error);
                return false;
            }
            configDirty = false;
            Console.WriteLine("設定を保存しました");
            return true;
        }

        void RetrySave_Click(object sender, RoutedEventArgs e) => SaveConfig();

        // ------------------------------------------------------------------
        // キーボードフック (ホットキーの設定用)
        // ------------------------------------------------------------------

        private void Hook_KeyDownEvent(object sender, KeyboardHook.KeyEventArg e)
        {
            if (IsInHotKeySetting)
            {
                e.TrashInput = true;
                suppressedHookKeys.Add(e.KeyCode);
                ActiveHotKeyView?.ApplyKeyDown(e.KeyCode);
                return;
            }

            if (ActiveHotKeyView?.IsPickerOpen == true && HotKeyBehaviourView.IsModifier(e.KeyCode))
            {
                e.TrashInput = true;
                suppressedHookKeys.Add(e.KeyCode);
                ActiveHotKeyView.ApplyPickerModifier(e.KeyCode, true);
            }
        }

        private void Hook_KeyUpEvent(object sender, KeyboardHook.KeyEventArg e)
        {
            bool wasSuppressed = suppressedHookKeys.RemoveKeyUp(e.KeyCode);
            if (wasSuppressed) e.TrashInput = true;

            var activeView = ActiveHotKeyView;
            if (IsInHotKeySetting)
            {
                if (activeView?.CompleteSetting(e.KeyCode) == true)
                    MarkConfigDirty();
                return;
            }

            if (wasSuppressed && activeView?.IsPickerOpen == true &&
                HotKeyBehaviourView.IsModifier(e.KeyCode))
                activeView.ApplyPickerModifier(e.KeyCode, false);
        }

        // ------------------------------------------------------------------
        // BLE
        // ------------------------------------------------------------------

        private async void StartBle() => await remoteSession.StartAsync();

        // 別端末の操作で、編集中の端末の画面を切り替えない。
        void OnRemoteProfileChanged(DeviceConfig device, int profile)
        {
            if (device == currentDevice) SelectProfileInUi(profile);
        }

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
            Dispatcher.UIThread.Invoke(() =>
            {
                if (input.ChangeProfile(deviceId, profile))
                    _ = synchronization.SendProfileAsync(deviceId, profile);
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
            if (checkingShutdown) return;
            this.Hide();
#if DEBUG
            ShutdownApp();
#endif
        }

        /// <summary>
        /// 後始末をして本当に終了する。トレイの「閉じる」から呼ばれる。
        /// </summary>
        internal async void ShutdownApp()
        {
            if (shuttingDown || checkingShutdown) return;
            checkingShutdown = true;
            try
            {
                // 直接保存する操作や移行済み設定も含め、終了時に最新状態を保存する。
                bool canExit = await SaveBeforeExit.ConfirmAsync(
                    () => { SaveConfig(); return !configDirty; },
                    () =>
                    {
                        Show();
                        WindowState = WindowState.Normal;
                        Activate();
                        return SaveFailureDialog.ShowAsync(this, saveError);
                    });
                if (!canExit) return;
                shuttingDown = true;
            }
            finally
            {
                checkingShutdown = false;
            }

            saveDebounce?.Stop();
            ConfigStore.ClearRunningMarker();

            input.ProfileChanged -= OnRemoteProfileChanged;
            remoteSession.Stop();
            hook.Unhook();
            Plugins.PluginLoader.ShutdownAll();

            // Avalonia の終了はライフタイム越し。Application に Shutdown は無い。
            var desktop = Avalonia.Application.Current?.ApplicationLifetime
                as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime;
            desktop?.Shutdown();
        }
    }
}
