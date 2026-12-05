using System.Diagnostics;
using Phone.Ble;
using Phone.Ble.Security;

namespace Phone
{
    public partial class MainPage : ContentPage
    {
        bool[,] hapticCooldown;
        private const int ProfileCount = 6;

        /// <summary>
        /// 表示できるボタンの上限。**製品としての上限ではない** (Phase 6b)。
        ///
        /// 8×8 や、タブレットモードの 10×10 といった製品仕様は PC 側だけが持つ
        /// (`ProfileConfig.EnsureSize`)。ここに同じ数字を置くと、モードが増えるたびに
        /// 両側を揃える必要が出て、ずれた瞬間に「押したボタンと違うキーが発火する」
        /// が復活する (buttonId = row*cols+col なので列数の食い違いは致命的)。
        ///
        /// この 256 は buttonId が 1 バイトである以上どうやっても超えられない天井で、
        /// 壊れた値で画面を組もうとして固まるのを防ぐためだけにある。
        /// </summary>
        private const int MaxButtons = 256;

        // PC から 0x10 が来るまでの暫定値。接続すればすぐ上書きされる。
        private const int DefaultCols = 4;
        private const int DefaultRows = 5;

        // 今画面に出ているグリッド。
        int _cols = DefaultCols;
        int _rows = DefaultRows;

        // PC から届いたレイアウト。プロファイルを切り替えたときに引き直す。
        // sliderCount は 6c で使う (今は受け取るだけ)。
        readonly Dictionary<int, (int Cols, int Rows, int SliderCount)> _layouts = new();

        /// <summary>
        /// 押下中のボタン。押した時点のプロファイルとIDを覚えておく。
        ///
        /// グリッドを組み直すとボタンの実体ごと消えるので Released が飛ばない。
        /// 押しっぱなしのまま消すと **PC 側でキーが押しっぱなしになる**ので、
        /// 組み直す前にここから release を送る。
        /// プロファイルを切り替えてから指を離した場合も、押した側へ release が行く。
        /// </summary>
        readonly Dictionary<Button, (int Profile, int ButtonId)> _held = new();

        // ------------------------------------------------------------------
        // Phase 6c: スライダー
        // ------------------------------------------------------------------

        /// <summary>
        /// 送信の最短間隔。**最大 30 回/秒** (Goal.md「スライダーの送信規約」)。
        /// UI の変更イベントを素通しすると BLE を溢れさせ、ボタン入力や
        /// キープアライブを詰まらせる。
        /// </summary>
        private const int SliderSendIntervalMs = 33;

        /// <summary>
        /// 操作バーの高さ。横方向にしか読まないので、指で掴みやすい太さだけあればよい。
        /// </summary>
        private const double SliderBarHeight = 60.0;

        /// <summary>画面に出しているスライダー 1 本ぶん。</summary>
        sealed class SliderView
        {
            public int Id;
            public bool IsRelative;
            public Label Caption;
            public Grid Control;
            public BoxView Fill;
            public Label ValueLabel;
            public BoxView RelativeBand;
            public BoxView RelativeLine;
            public Label RelativeValue;
            public GraphicsView Input;

            /// <summary>絶対値で最後に送った値。変わっていなければ送らない。</summary>
            public int LastSent = -1;
            public int CurrentValue;

            /// <summary>PC からの 0x15 を反映している間は true。送り返さないため。</summary>
            public bool Applying;
            public bool IsDragging;
            public double StartX;
            public double LastX;
            public int CurrentNotches;
            public int SentNotches;
            public int GestureProfile;
        }

        readonly List<SliderView> _sliders = new();

        /// <summary>PC から届いたスライダー定義。プロファイル別に持つ。</summary>
        readonly Dictionary<(int Profile, int SliderId), (bool Relative, string Label)> _sliderDefs = new();

        /// <summary>今つまんでいるスライダーの本数。0 になったら送信タイマーを止める。</summary>
        int _slidersBeingDragged;

        IDispatcherTimer _sliderTimer;

        private int ProfileMode = 0;

        readonly BleCentral _ble = new();
        readonly List<string> _logLines = new();
        bool _showDiagnostics;

        /// <summary>ペアリング画面 (QRReading) から使う。</summary>
        internal BleCentral Ble => _ble;

        // ペアリング済みの PC。BLE アドレスが分かるとスキャンを飛ばして直結できる。
        PairedPc _pairedPc;

        /// <summary>
        /// 利用者が「繋がっていてほしい」と思っているか (Phase 6g)。
        /// 接続ボタンで true、切断ボタンで false。
        /// **自分で切ったのに勝手に繋ぎ直さない**ために持つ。
        /// </summary>
        bool _wantConnection;

        /// <summary>
        /// 切断ボタンで切ったか。画面を出し入れするたびに自動接続が走ると、
        /// **切る手段が無くなる**。もう一度「接続」を押すまで自動では繋がない。
        /// </summary>
        bool _userDisconnected;

        /// <summary>
        /// 再接続の待ち時間。1 回目は待たない (探索が 1 秒で終わるようになったので、
        /// 落ちた直後に試すのが一番速い)。粘るほど間隔を空けて電池を守る。
        ///
        /// PC が消えている間はここで頭打ちのまま回り続ける。**1 回あたりの
        /// 費用が小さいことが前提**なので、輪からは遅い経路を使わない
        /// (`allowSlowScan: false`)。
        /// </summary>
        static readonly int[] RetryDelaysMs = [0, 1000, 3000, 8000, 20000, 30000, 60000];

        /// <summary>走っている再接続の輪。二重に回さないための印も兼ねる。</summary>
        CancellationTokenSource _reconnect;

        /// <summary>
        /// 今まさに接続を試している最中か。
        ///
        /// **これが無いと再接続が二重に走る。** 探索は候補に繋いでは離すので、
        /// その離した分が切断イベントとして上がってくる。それを「落ちた」と
        /// 受け取ると、走っている接続の裏でもう 1 本接続を始めてしまう。
        /// </summary>
        bool _connecting;
        bool _loadingConnection = true;
        bool _manualConnection;

        // Bluetooth がオフの間、画面へ戻るたびに OS の確認を重ねない。
        // オンになったことを確認できたら戻し、次にオフになった際は再度案内する。
        bool _bluetoothEnableRequested;

        bool ConnectionBusy => _loadingConnection || _manualConnection || _connecting;

        // PC から届いたボタンラベル。プロファイルを切り替えても正しく出せるよう保持する。
        readonly Dictionary<(int Profile, int ButtonId), string> _labels = new();

        public static MainPage Instance { get; private set; }

        public MainPage()
        {
            InitializeComponent();
            _showDiagnostics = DisplaySettings.ShowDiagnostics;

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

            BuildDeck(DefaultCols, DefaultRows);
            RefreshProfileSelection();

            _sliderTimer = Dispatcher.CreateTimer();
            _sliderTimer.Interval = TimeSpan.FromMilliseconds(SliderSendIntervalMs);
            _sliderTimer.Tick += OnSliderTick;

            _ble.Log += AppendLog;
            _ble.ConnectionStateChanged += () => MainThread.BeginInvokeOnMainThread(UpdateConnectionState);
            _ble.StateReceived += OnStateReceived;
            _ble.Disconnected += OnBleDisconnected;

            Instance = this;
        }

        /// <summary>
        /// ボタングリッドを組み直す (Phase 6a)。UI スレッドで呼ぶこと。
        /// 同じサイズなら何もしないので、レイアウトが来るたびに呼んでよい。
        /// </summary>
        void BuildDeck(int cols, int rows)
        {
            // **列数は丸めない。** buttonId = row*cols+col なので、PC と違う列数で
            // 組むと押したボタンと違うキーが発火する。狭くて押しにくくても、
            // 間違ったキーを送るよりましなので PC の言うとおりに組む。
            int wantCols = Math.Clamp(cols, 1, MaxButtons);

            // 行は切っても id の対応は変わらない (見えなくなるだけ) ので、
            // 天井を超える分はこちらで削る。
            int wantRows = Math.Max(rows, 1);
            int roomForRows = Math.Max(1, MaxButtons / wantCols);
            if (wantRows > roomForRows) wantRows = roomForRows;

            if (wantCols != cols || wantRows != rows)
                AppendLog($"グリッドが天井を超えています ({cols}x{rows})。{wantCols}x{wantRows} に切り詰めました。");

            // 中身があって同じサイズなら組み直さない。押下中のボタンを
            // 無駄に release してしまうため。
            if (wantCols == _cols && wantRows == _rows && ControlButtonDeck.Children.Count > 0)
                return;

            ReleaseHeldButtons();
            StopSliderSending();

            _cols = wantCols;
            _rows = wantRows;
            hapticCooldown = new bool[_cols, _rows];

            ControlButtonDeck.Children.Clear();
            ControlButtonDeck.ColumnDefinitions.Clear();
            ControlButtonDeck.RowDefinitions.Clear();

            for (int i = 0; i < _cols; i++)
                ControlButtonDeck.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < _rows; i++)
                ControlButtonDeck.RowDefinitions.Add(new RowDefinition());

            for (int i = 0; i < _cols * _rows; i++)
            {
                var button = new Button();

                button.Text = _showDiagnostics ? i.ToString() : "";
                button.Margin = new Thickness(6);
                button.Released += ControlButtonUp;
                button.Pressed += ControlButtonDown;
                Grid.SetColumn(button, i % _cols);
                Grid.SetRow(button, i / _cols);
                ControlButtonDeck.Children.Add(button);
            }
        }

        /// <summary>
        /// スライダーを本数ぶん組み直す (Phase 6c)。UI スレッドで呼ぶこと。
        ///
        /// 本数は PC から 0x10 で届く。**スマホ側は本数をハードコードしない。**
        /// 上限で丸めてもボタンと違って id の対応は崩れない (sliderId = 並び順で、
        /// 減らせば末尾が消えるだけ) ので、ここで天井を掛けても安全。
        /// </summary>
        void BuildSliders(int count)
        {
            count = Math.Clamp(count, 0, CrkProtocol.MaxSliders);

            if (count != _sliders.Count)
            {
                StopSliderSending();
                SliderArea.Children.Clear();
                _sliders.Clear();

                for (int i = 0; i < count; i++)
                {
                    var view = new SliderView { Id = i };

                    view.Caption = new Label { FontSize = 12, Opacity = 0.8, VerticalOptions = LayoutOptions.Center };
                    view.Fill = new BoxView { HorizontalOptions = LayoutOptions.Start, WidthRequest = 0 };
                    view.Fill.SetAppThemeColor(BoxView.ColorProperty, Colors.DodgerBlue, Colors.LightBlue);
                    view.ValueLabel = new Label { FontSize = 12, HorizontalOptions = LayoutOptions.End, VerticalOptions = LayoutOptions.Center, Margin = new Thickness(0, 0, 10, 0) };
                    view.RelativeBand = new BoxView { Opacity = 0.35, IsVisible = false, HorizontalOptions = LayoutOptions.Start };
                    view.RelativeBand.SetAppThemeColor(BoxView.ColorProperty, Colors.DodgerBlue, Colors.LightBlue);
                    view.RelativeLine = new BoxView { WidthRequest = 2, IsVisible = false, HorizontalOptions = LayoutOptions.Start };
                    view.RelativeLine.SetAppThemeColor(BoxView.ColorProperty, Colors.Black, Colors.White);
                    view.RelativeValue = new Label { FontSize = 12, IsVisible = false, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center };
                    view.Control = new Grid { HeightRequest = SliderBarHeight };
                    view.Control.IsClippedToBounds = true;
                    view.Control.SetAppThemeColor(Grid.BackgroundColorProperty, Colors.LightGray, Colors.DarkGray);
                    view.Control.SizeChanged += (s, e) => { if (!view.IsRelative) SetAbsoluteVisual(view, view.CurrentValue); };
                    view.Control.Children.Add(view.Fill);
                    view.Control.Children.Add(view.RelativeBand);
                    view.Control.Children.Add(view.RelativeLine);
                    view.Control.Children.Add(view.ValueLabel);
                    view.Control.Children.Add(view.RelativeValue);
                    view.Input = new GraphicsView { BackgroundColor = Colors.Transparent, InputTransparent = false };
                    view.Input.StartInteraction += (s, e) => { if (e.Touches.Any()) OnSliderTouch(view, e.Touches[0]); };
                    view.Input.DragInteraction += (s, e) => { if (e.Touches.Any()) OnSliderTouch(view, e.Touches[0]); };
                    view.Input.EndInteraction += (s, e) => OnSliderTouchEnd(view, e.Touches.Any() ? e.Touches[0] : new Point(view.LastX, 0));
                    view.Input.CancelInteraction += (s, e) => OnSliderTouchEnd(view, new Point(view.LastX, 0));
                    view.Control.Children.Add(view.Input);
                    SemanticProperties.SetDescription(view.Control, $"スライダー {i + 1}。横方向に操作");

                    var row = new Grid { HeightRequest = SliderBarHeight };
                    row.Children.Add(view.Control);
                    SliderArea.Add(view.Caption);
                    SliderArea.Add(row);
                    _sliders.Add(view);
                }

                SliderArea.IsVisible = count > 0;
            }

            ApplySliderDefs();
        }

        /// <summary>定義 (ラベルと種類) を今のプロファイルのものに貼り直す。</summary>
        void ApplySliderDefs()
        {
            foreach (var view in _sliders)
            {
                bool relative = false;
                string label = null;
                if (_sliderDefs.TryGetValue((ProfileMode, view.Id), out var def))
                {
                    relative = def.Relative;
                    label = def.Label;
                }

                view.IsRelative = relative;
                view.Caption.Text = string.IsNullOrEmpty(label)
                    ? $"スライダー {view.Id + 1}{(relative ? " (相対)" : "")}"
                    : label;

                view.Applying = true;
                try
                {
                    if (relative)
                    {
                        // v4相対バーはタッチ開始点をゼロとする。
                        view.CurrentNotches = view.SentNotches = 0;
                        view.Fill.IsVisible = false;
                        view.ValueLabel.IsVisible = false;
                        view.RelativeBand.IsVisible = view.RelativeLine.IsVisible = view.RelativeValue.IsVisible = false;
                    }
                    else
                    {
                        view.Fill.IsVisible = true;
                        view.ValueLabel.IsVisible = true;
                        view.CurrentValue = 0;
                        view.ValueLabel.Text = "0%";
                        view.Fill.WidthRequest = 0;
                    }
                    view.LastSent = -1;
                }
                finally
                {
                    view.Applying = false;
                }
            }
        }

        void OnSliderTouch(SliderView view, Point point)
        {
            if (!view.IsDragging)
            {
                view.IsDragging = true;
                view.GestureProfile = ProfileMode;
                view.StartX = point.X;
                view.LastX = point.X;
                view.CurrentNotches = view.SentNotches = 0;
                _slidersBeingDragged++;
                if (!_sliderTimer.IsRunning) _sliderTimer.Start();
            }
            view.LastX = point.X;
            if (view.IsRelative)
            {
                view.CurrentNotches = SliderGestureMath.RelativeNotches(view.StartX, point.X);
                UpdateRelativeOverlay(view, point.X - view.StartX);
            }
            else
            {
                SetAbsoluteVisual(view, SliderGestureMath.AbsoluteValue(point.X, view.Control.Width));
                if (!_sliderTimer.IsRunning) _sliderTimer.Start();
            }
        }

        void OnSliderTouchEnd(SliderView view, Point point)
        {
            if (!view.IsDragging) return;
            OnSliderTouch(view, point);
            if (view.IsRelative) FinishRelative(view);
            else FinishAbsolute(view, view.CurrentValue);
        }

        /// <summary>33ms ごとに、変化があったスライダーだけ送る。</summary>
        void OnSliderTick(object sender, EventArgs e)
        {
            if (!_ble.IsConnected) { StopSliderSending(); return; }

            foreach (var view in _sliders)
            {
                if (view.IsRelative)
                {
                    // 開始点からの移動量との差分だけを送る。停止中は送信しない。
                    int pending = view.CurrentNotches - view.SentNotches;
                    if (pending == 0) continue;
                    int chunk = Math.Clamp(pending, -127, 127);
                    view.SentNotches += chunk;
                    _ = _ble.SendSliderDeltaAsync(view.GestureProfile, view.Id, (sbyte)chunk);
                }
                else
                {
                    // 値が変わっていなければ送らない。
                    int value = view.CurrentValue;
                    if (value == view.LastSent) continue;
                    view.LastSent = value;
                    _ = _ble.SendSliderAbsoluteAsync(view.GestureProfile, view.Id,
                        (byte)Math.Clamp(value, 0, 255));
                }
            }

            // つまんでいないのに動きも無いなら止める
            if (_slidersBeingDragged == 0)
                StopSliderSending();
        }

        void UpdateRelativeOverlay(SliderView view, double x)
        {
            view.RelativeLine.IsVisible = view.RelativeBand.IsVisible = view.RelativeValue.IsVisible = true;
            double start = Math.Clamp(view.StartX, 0, view.Control.Width);
            double end = Math.Clamp(view.StartX + x, 0, view.Control.Width);
            view.RelativeLine.TranslationX = start;
            view.RelativeBand.TranslationX = Math.Min(start, end);
            view.RelativeBand.WidthRequest = Math.Abs(end - start);
            view.RelativeValue.Text = view.CurrentNotches == 0 ? "0" : $"{view.CurrentNotches:+#;-#;0}  {(view.CurrentNotches > 0 ? "→" : "←")}";
        }

        void FinishRelative(SliderView view)
        {
            int pending = view.CurrentNotches - view.SentNotches;
            var chunks = SliderGestureMath.SplitDelta(pending).ToArray();
            view.SentNotches = view.CurrentNotches;
            view.IsDragging = false;
            view.RelativeLine.IsVisible = view.RelativeBand.IsVisible = view.RelativeValue.IsVisible = false;
            if (_slidersBeingDragged > 0) _slidersBeingDragged--;
            if (_slidersBeingDragged == 0) StopSliderSending();
            _ = SendRelativeCompletionAsync(view.GestureProfile, view.Id, chunks);
        }

        async Task SendRelativeCompletionAsync(int profile, int sliderId, IReadOnlyList<sbyte> chunks)
        {
            foreach (var chunk in chunks)
                await _ble.SendSliderDeltaAsync(profile, sliderId, chunk);
            await _ble.SendSliderDeltaAsync(profile, sliderId, 0);
        }

        void SetAbsoluteVisual(SliderView view, int value)
        {
            view.ValueLabel.Text = $"{value * 100 / 255}%";
            view.Fill.WidthRequest = Math.Max(0, view.Control.Width * value / 255.0);
            view.CurrentValue = value;
        }

        void FinishAbsolute(SliderView view, int value)
        {
            SetAbsoluteVisual(view, value);
            _ = _ble.SendSliderAbsoluteAsync(view.GestureProfile, view.Id, (byte)value);
            view.IsDragging = false;
            if (_slidersBeingDragged > 0) _slidersBeingDragged--;
            if (_slidersBeingDragged == 0) StopSliderSending();
        }

        void StopSliderSending()
        {
            foreach (var view in _sliders)
            {
                if (view.IsDragging && view.IsRelative)
                {
                    int pending = view.CurrentNotches - view.SentNotches;
                    var chunks = SliderGestureMath.SplitDelta(pending).ToArray();
                    if (_ble.IsConnected) _ = SendRelativeCompletionAsync(view.GestureProfile, view.Id, chunks);
                }
                view.IsDragging = false;
                if (view.RelativeLine is not null)
                    view.RelativeLine.IsVisible = view.RelativeBand.IsVisible = view.RelativeValue.IsVisible = false;
                view.CurrentNotches = view.SentNotches = 0;
            }
            _slidersBeingDragged = 0;
            if (_sliderTimer is not null && _sliderTimer.IsRunning) _sliderTimer.Stop();
        }

        /// <summary>
        /// 押下中のボタンを全て release する。グリッドを組み直す直前に呼ぶ。
        /// これを飛ばすと PC 側でキーが押しっぱなしになる。
        /// </summary>
        void ReleaseHeldButtons()
        {
            if (_held.Count == 0) return;

            var pressed = _held.Values.ToArray();
            _held.Clear();

            AppendLog($"グリッドを組み直すので {pressed.Length} 個を release します。");
            foreach (var p in pressed)
                _ = _ble.SendButtonAsync(p.Profile, p.ButtonId, pressed: false);
        }

        /// <summary>今のプロファイルのレイアウトを画面に反映する。UI スレッドで呼ぶこと。</summary>
        void ApplyLayoutForCurrentProfile()
        {
            if (_layouts.TryGetValue(ProfileMode, out var layout))
            {
                BuildDeck(layout.Cols, layout.Rows);
                BuildSliders(layout.SliderCount);
            }
            else
            {
                BuildSliders(0);
            }

            RefreshLabels();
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

                    foreach (var key in _sliderDefs.Keys.Where(k => k.Profile == begin).ToList())
                        _sliderDefs.Remove(key);

                    if (data.Length < 5) break;

                    // ラベル (0x11) と定義 (0x16) が来る前に組み直しておく。
                    // 後だと貼る先が無い。
                    _layouts[begin] = (data[2], data[3], data[4]);
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        if (begin != ProfileMode) return;
                        BuildDeck(data[2], data[3]);
                        BuildSliders(data[4]);
                    });
                    break;

                case CrkProtocol.OpLayoutEnd:
                    if (data.Length < 2) return;
                    int end = data[1];
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        if (end == ProfileMode) ApplyLayoutForCurrentProfile();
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

                case CrkProtocol.OpSliderDef:
                    // [0]=opcode [1]=profile [2]=sliderId [3]=mode [4..]=UTF-8 のラベル
                    if (data.Length < CrkProtocol.SliderDefHeaderBytes) return;
                    int defProfile = data[1];
                    int defSlider = data[2];
                    bool defRelative = data[3] == CrkProtocol.SliderModeRelative;
                    string defLabel = data.Length > CrkProtocol.SliderDefHeaderBytes
                        ? System.Text.Encoding.UTF8.GetString(
                            data, CrkProtocol.SliderDefHeaderBytes,
                            data.Length - CrkProtocol.SliderDefHeaderBytes)
                        : string.Empty;

                    _sliderDefs[(defProfile, defSlider)] = (defRelative, defLabel);
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        if (defProfile == ProfileMode) ApplySliderDefs();
                    });
                    break;

                case CrkProtocol.OpSliderValue:
                    // [0]=opcode [1]=profile [2]=sliderId [3]=value
                    // 他のアプリで音量が変わったときにツマミを合わせるためのもの。
                    if (data.Length < 4) return;
                    int valProfile = data[1];
                    int valSlider = data[2];
                    byte value = data[3];
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        if (valProfile != ProfileMode) return;
                        ApplySliderValue(valSlider, value);
                    });
                    break;

                case CrkProtocol.OpProfileChanged:
                    // [0]=opcode [1]=profile
                    // PC 側の都合で面を切り替えられた。**0x02 は送り返さない。**
                    if (data.Length < 2) return;
                    int wantProfile = data[1];
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        if (wantProfile < 0 || wantProfile >= ProfileCount) return;

                        // 同じ面なら何もしない。組み直すと押下中のボタンを
                        // 無駄に release してしまう。
                        if (wantProfile == ProfileMode) return;

                        AppendLog($"PC から面 {wantProfile + 1} に切り替えられました。");
                        SwitchProfile(wantProfile);
                    });
                    break;
            }
        }

        /// <summary>
        /// PC から届いた現在値をツマミに反映する。
        /// **つまんでいる間は無視する。** 触っている指の下でツマミが飛ぶと操作できない。
        /// </summary>
        void ApplySliderValue(int sliderId, byte value)
        {
            var view = _sliders.Find(v => v.Id == sliderId);
            if (view is null || view.IsRelative) return;
            if (view.IsDragging) return;

            view.Applying = true;
            try
            {
            SetAbsoluteVisual(view, value);
            view.LastSent = value;
            }
            finally
            {
                view.Applying = false;
            }
        }

        void ApplyLabel(int buttonId, string label)
        {
            var button = GetControlButtonById(buttonId);
            if (button == null) return;

            button.Text = string.IsNullOrEmpty(label)
                ? (_showDiagnostics ? buttonId.ToString() : "") : label;
        }

        /// <summary>プロファイル切り替え時に、そのプロファイルのラベルを貼り直す。</summary>
        void RefreshLabels()
        {
            for (int i = 0; i < _cols * _rows; i++)
                ApplyLabel(i, _labels.TryGetValue((ProfileMode, i), out var label) ? label : null);
        }

        Button GetControlButtonById(int buttonId) =>
            GetControlButton(buttonId % _cols, buttonId / _cols);

        void AppendLog(string message)
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                _logLines.Add($"{DateTime.Now:HH:mm:ss.fff} {message}");
                if (_logLines.Count > 60) _logLines.RemoveRange(0, _logLines.Count - 60);
                if (_showDiagnostics)
                {
                    LogLabel.Text = string.Join("\n", _logLines);
                    _ = LogScroll.ScrollToAsync(0, LogLabel.Height, false);
                }
            });
        }

        void UpdateConnectionState()
        {
            // 認証済みかどうかは黙って隠さない。未認証だと PC がボタンを捨てるので、
            // 「繋がっているのに効かない」の理由がここに出ていないと分からなくなる。
            string name = _pairedPc?.Name;
            if (string.IsNullOrWhiteSpace(name)) name = "PC";

            if (_loadingConnection)
                ConnectionState.Text = "接続先を読み込んでいます…";
            else if (_connecting)
                ConnectionState.Text = _ble.IsConnected ? $"認証中 ({name})" : $"接続中 ({name})";
            else if (_ble.IsConnected)
                ConnectionState.Text = _ble.IsAuthenticated ? $"接続済み ({name})" : $"接続済み ({name} / 未認証)";
            else if (_pairedPc is null)
                ConnectionState.Text = "未接続 (未ペアリング)";
            else
                ConnectionState.Text = $"未接続 ({name})";

            ConnectButton.IsEnabled = !ConnectionBusy;
            ConnectButton.Text = _loadingConnection ? "準備中…"
                : _connecting ? "接続中…"
                : _manualConnection ? "処理中…"
                : _reconnect is not null ? "自動接続を停止"
                : _ble.IsConnected ? "切断" : "接続";
        }

        private async void ConnectButton_Clicked(object sender, EventArgs e)
        {
            // 見た目の無効化だけでなく、キュー済みのクリックも入口で拒否する。
            if (ConnectionBusy) return;
            if (_reconnect is not null)
            {
                _wantConnection = false;
                _userDisconnected = true;
                StopAutoReconnect();
                return;
            }
            _manualConnection = true;
            bool retryAutomatically = false;
            UpdateConnectionState();
            try
            {
                if (_ble.IsConnected)
                {
                    // **先に意思を下ろす。** 切断イベントが上がってから
                    // 下ろしたのでは、その隙に再接続の輪が回り始める。
                    _wantConnection = false;
                    _userDisconnected = true;
                    StopAutoReconnect();
                    await _ble.DisconnectAsync();
                }
                else
                {
                    if (!await BlePermissions.RequestAsync())
                    {
                        AppendLog("BLE の権限が許可されませんでした。");
                        await DisplayAlertAsync("Bluetoothの権限が必要です",
                            "PCに接続するには、端末の設定でBluetoothまたは付近のデバイスへのアクセスを許可してください。", "OK");
                        return;
                    }
                    _wantConnection = true;
                    _userDisconnected = false;

                    _connecting = true;
                    UpdateConnectionState();
                    bool connected;
                    try { connected = await _ble.ConnectAsync(_pairedPc); }
                    finally { _connecting = false; }

                    // 押して駄目だったときも、そのまま粘る。
                    retryAutomatically = !connected;

                    if (connected)
                    {
                        // Phase 6f: PC の ActiveProfile は保存こそされないが、
                        // **PC アプリが動いている限りメモリに残る**。こちらが
                        // 落ちて 1 面に戻ってから繋ぎ直しても、PC は前の面を
                        // 覚えたままで、スライダーの現在値 (0x15) が違う面の
                        // ツマミ宛に飛ぶ。こちらが捨てるので音量が合わなくなる。
                        // 接続した時点ではスマホが正で、PC がこちらに合わせる。
                        await _ble.SendProfileChangeAsync(ProfileMode);
                    }
                }
            }
            finally
            {
                _manualConnection = false;
                if (retryAutomatically) StartAutoReconnect();
                UpdateConnectionState();
            }
        }

        private Button GetControlButton(int column, int row)
        {
            if (row >= _rows || column >= _cols) return null;
            return ControlButtonDeck.Children.OfType<Button>()
                .Where(b => Grid.GetRow(b) == row && Grid.GetColumn(b) == column).FirstOrDefault();
        }

        int ButtonIdOf(Button button) =>
            Grid.GetRow(button) * _cols + Grid.GetColumn(button);

        private async void OnProfileButtonPressed(object sender, EventArgs e)
        {
            var button = sender as Button;
            HapticFeedback.Default.Perform(HapticFeedbackType.LongPress);

            SwitchProfile(Grid.GetColumn(button));
            await _ble.SendProfileChangeAsync(ProfileMode);
        }

        /// <summary>
        /// 面を切り替えて画面を貼り直す。**PC への通知は含まない。**
        /// UI スレッドで呼ぶこと。
        ///
        /// Phase 6f: PC 側から 0x13 で切り替えられたときも同じ処理を通すので、
        /// 通知だけ切り離してある。**0x13 を受けて 0x02 を送り返してはいけない**
        /// (ループになる)。
        /// </summary>
        void SwitchProfile(int profile)
        {
            ProfileMode = profile;
            RefreshProfileSelection();

            // 押しっぱなしのまま面が変わると release が別の面へ飛ぶ。
            // BuildDeck はサイズが同じなら組み直さない = release もしないので、
            // ここで畳んでおく。押した時点の面へ返すので取り違えない。
            ReleaseHeldButtons();

            // 面が変わるとスライダーの意味も変わる。送りかけを止める。
            StopSliderSending();

            // 面ごとにグリッドサイズが違うことがあるので、ラベルだけでなく形も貼り直す。
            ApplyLayoutForCurrentProfile();
        }

        void RefreshProfileSelection()
        {
            foreach (var button in ProfileSelect.Children.OfType<Button>())
            {
                bool selected = Grid.GetColumn(button) == ProfileMode;
                button.BorderWidth = selected ? 3 : 0;
                button.BorderColor = (Color)Application.Current.Resources["Cyan100Accent"];
                button.SetAppThemeColor(Button.BackgroundColorProperty,
                    (Color)Application.Current.Resources[selected ? "Primary" : "Secondary"],
                    (Color)Application.Current.Resources[selected ? "White" : "Gray600"]);
                button.SetAppThemeColor(Button.TextColorProperty,
                    (Color)Application.Current.Resources[selected ? "White" : "Primary"],
                    (Color)Application.Current.Resources[selected ? "Primary" : "White"]);
                button.FontAttributes = selected ? FontAttributes.Bold : FontAttributes.None;
                SemanticProperties.SetDescription(button,
                    $"プロファイル {Grid.GetColumn(button) + 1}{(selected ? "、選択中" : "")}");
            }
        }

        private async void ControlButtonDown(object sender, EventArgs e)
        {
            HapticFeedback.Default.Perform(HapticFeedbackType.LongPress);
            Button button = (Button)sender;

            int buttonId = ButtonIdOf(button);
            _held[button] = (ProfileMode, buttonId);
            await _ble.SendButtonAsync(ProfileMode, buttonId, pressed: true);

            // 待っている間にグリッドが組み直されると配列ごと差し替わるので、
            // 押した時点の配列を掴んでおく。
            var cooldown = hapticCooldown;
            int col = Grid.GetColumn(button), row = Grid.GetRow(button);

            SetCooldown(cooldown, col, row, true);
            await Task.Delay(100);
            SetCooldown(cooldown, col, row, false);
        }

        private async void ControlButtonUp(object sender, EventArgs e)
        {
            Button button = (Button)sender;

            // 押した時点のプロファイルへ返す。押している最中に面を切り替えると、
            // 今の ProfileMode に送っては押した側のキーが残る。
            //
            // 記録が無いなら押していないボタンなので何も送らない。
            // グリッドを組み直した直後、指を離した位置に**新しく生えたボタン**が
            // Released を上げてくることがある (押されてはいない)。そのまま送ると
            // 別の指が押している同じIDのボタンを横から離してしまう。
            // 押していた分は組み直しの直前に ReleaseHeldButtons が送り終えている。
            if (!_held.Remove(button, out var press)) return;

            await _ble.SendButtonAsync(press.Profile, press.ButtonId, pressed: false);

            if (!GetCooldown(hapticCooldown, Grid.GetColumn(button), Grid.GetRow(button)))
                HapticFeedback.Default.Perform(HapticFeedbackType.Click);
        }

        static bool InRange(bool[,] map, int col, int row) =>
            map != null && col >= 0 && row >= 0
            && col < map.GetLength(0) && row < map.GetLength(1);

        static bool GetCooldown(bool[,] map, int col, int row) =>
            InRange(map, col, row) && map[col, row];

        static void SetCooldown(bool[,] map, int col, int row, bool value)
        {
            if (InRange(map, col, row)) map[col, row] = value;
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
            _loadingConnection = true;
            UpdateConnectionState();
            try
            {
                _showDiagnostics = DisplaySettings.ShowDiagnostics;
                DiagnosticsPanel.IsVisible = _showDiagnostics;
                LogLabel.Text = _showDiagnostics ? string.Join("\n", _logLines) : "";
                RefreshLabels();
                DeviceDisplay.Current.KeepScreenOn = true;

                if (BluetoothPowerPrompt.IsOn)
                {
                    _bluetoothEnableRequested = false;
                }
                else if (!_bluetoothEnableRequested)
                {
                    _bluetoothEnableRequested =
                        await BluetoothPowerPrompt.EnsureRequestedAsync(this);
                }

                // 設定から戻ったときにも接続先を読み直す。
                _pairedPc = await PairingStore.LoadSelectedAsync();
                if (_ble.IsConnected && _ble.ConnectedAddress != _pairedPc?.BleAddress)
                {
                    AppendLog("つなぐ相手が変わったので切断します。");
                    await _ble.DisconnectAsync();
                }
            }
            finally
            {
                _loadingConnection = false;
                UpdateConnectionState();
            }
            // Phase 6g: ペアリング済みなら押さずに繋ぐ。
            if (_pairedPc is not null && !_ble.IsConnected && !_userDisconnected)
            {
                _wantConnection = true;
                StartAutoReconnect();
            }
        }

        // ------------------------------------------------------------------
        // Phase 6g: 自動再接続
        //
        // 6f までは毎回「接続」を押していた。押さずに済むようにするだけの話だが、
        // **探索が速くなるまでは入れてはいけない機能**だった。以前は 1 回の
        // 探索に 2〜3 分かかり、その間ずっと近くの他人の機器に片っ端から
        // 繋ぎに行っていた (Goal.md「接続が遅い理由と直し方 (6g)」)。
        // 今は絞り込みが 1 秒で終わるので、繰り返しても実害が無い。
        // ------------------------------------------------------------------

        /// <summary>接続が失われたとき。利用者が望んでいるなら繋ぎ直す。</summary>
        void OnBleDisconnected()
        {
            if (!_wantConnection) return;
            MainThread.BeginInvokeOnMainThread(StartAutoReconnect);
        }

        /// <summary>再接続の輪を回し始める。既に回っていれば何もしない。</summary>
        void StartAutoReconnect()
        {
            if (!_wantConnection || _pairedPc is null) return;
            if (_reconnect is not null) return;
            if (ConnectionBusy) return;
            if (_ble.IsConnected) return;

            var cts = new CancellationTokenSource();
            _reconnect = cts;
            UpdateConnectionState();
            _ = ReconnectLoopAsync(cts);
        }

        void StopAutoReconnect()
        {
            _reconnect?.Cancel();
            // 終了するまでは所有権を残し、新しい接続処理を重ねない。
        }

        async Task ReconnectLoopAsync(CancellationTokenSource cts)
        {
            var ct = cts.Token;
            try
            {
                for (int attempt = 0; ; attempt++)
                {
                    int delay = RetryDelaysMs[Math.Min(attempt, RetryDelaysMs.Length - 1)];
                    if (delay > 0) await Task.Delay(delay, ct);

                    // 待っている間に事情が変わることがある。毎周確かめる。
                    if (ct.IsCancellationRequested || !_wantConnection) return;
                    if (_ble.IsConnected) return;
                    if (_pairedPc is null) return;

                    AppendLog($"自動接続を試します ({attempt + 1} 回目)。");

                    _connecting = true;
                    UpdateConnectionState();
                    try
                    {
                        if (await _ble.ConnectAsync(_pairedPc, ct: ct, allowSlowScan: false))
                        {
                            // 初期同期が終わるまで接続操作を受け付けない。
                            await _ble.SendProfileChangeAsync(ProfileMode);
                            return;
                        }
                    }
                    finally
                    {
                        _connecting = false;
                        UpdateConnectionState();
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // 切断ボタンか画面の終了。何も言わずに畳む。
            }
            catch (Exception ex)
            {
                AppendLog($"自動接続で例外: {ex.Message}");
            }
            finally
            {
                if (ReferenceEquals(_reconnect, cts)) _reconnect = null;
                cts.Dispose();
                MainThread.BeginInvokeOnMainThread(UpdateConnectionState);
            }
        }

        private async void ToolbarItem_Clicked(object sender, EventArgs e)
        {
            await Navigation.PushAsync(new SettingPage());
        }
    }
}
