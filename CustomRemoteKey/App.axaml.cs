using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using System;
using System.Threading;

namespace CustomRemoteKey
{
    /// <summary>
    /// App.axaml の相互作用ロジック。
    /// </summary>
    public partial class App : Application
    {
        // 多重起動を防ぐ。単なる作法の問題ではなく、二重に起動すると
        //   - 同じ Service UUID の GATT サーバが2つ登録され、スマホがどちらに繋がるか不定になる
        //   - グローバルキーフックが二重にかかる
        //   - config.json を両方が書き、後勝ちで設定が消える
        // という実害が出る。
        const string MutexName = "CustomRemoteKey.SingleInstance";
        const string ShowWindowEventName = "CustomRemoteKey.ShowWindow";

        Mutex instanceMutex;
        EventWaitHandle showWindowEvent;
        TrayIcon tray;

        public override void Initialize() => AvaloniaXamlLoader.Load(this);

        public override void OnFrameworkInitializationCompleted()
        {
            var desktop = ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
            if (desktop == null)
            {
                base.OnFrameworkInitializationCompleted();
                return;
            }

            // **タスクトレイに隠れて動き続けるアプリなので、
            // 「最後のウィンドウが閉じたら終了」では困る。**
            // 閉じるボタンは Hide するだけで、終了はトレイのメニューから。
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            instanceMutex = new Mutex(true, MutexName, out bool isFirstInstance);

            if (!isFirstInstance)
            {
                // 既に起動しているので、そちらのウィンドウを出させて自分は終了する
                EventWaitHandle existing;
                if (EventWaitHandle.TryOpenExisting(ShowWindowEventName, out existing))
                {
                    existing.Set();
                    existing.Dispose();
                }

                instanceMutex.Dispose();
                instanceMutex = null;
                desktop.Shutdown();
                return;
            }

            desktop.Exit += (s, e) => Cleanup();

            StartShowWindowListener();
            BuildTrayIcon();

            // **desktop.MainWindow には入れない。** 入れると Avalonia が
            // 起動時に Show してしまい、「既定ではトレイに隠れている」という
            // 振る舞いが変わる。ウィンドウの持ち主が要るところ
            // (ShowDialog など) では MainWindow.Instance を使う。
            new MainWindow();

            base.OnFrameworkInitializationCompleted();
        }

        // ------------------------------------------------------------------
        // タスクトレイ
        // ------------------------------------------------------------------

        /// <summary>
        /// トレイのアイコンとメニュー。Hardcodet.NotifyIcon.Wpf の置き換え
        /// (Avalonia の <see cref="TrayIcon"/> は標準添付)。
        ///
        /// <b>ダブルクリックは無い。</b>Avalonia の TrayIcon が持つのは
        /// <c>Clicked</c> だけなので、**シングルクリックで開く**ようにした。
        /// 取りこぼしても困らないよう、メニューにも「開く」を置いてある。
        /// </summary>
        void BuildTrayIcon()
        {
            var menu = new NativeMenu();

            var open = new NativeMenuItem("開く");
            open.Click += (s, e) => ShowMainWindow();
            menu.Add(open);

            var close = new NativeMenuItem("閉じる");
            close.Click += (s, e) => MainWindow.Instance?.ShutdownApp();
            menu.Add(close);

            tray = new TrayIcon
            {
                ToolTipText = "CustomRemoteKey",
                Menu = menu,
                IsVisible = true,
            };
            tray.Clicked += (s, e) => ShowMainWindow();

            // アイコンが読めなくてもアプリは動く。ここで落とすほどのものではない。
            try
            {
                using (var stream = AssetLoader.Open(
                    new Uri("avares://CustomRemoteKey/Resources/TrayIcon.png")))
                {
                    tray.Icon = new WindowIcon(stream);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("トレイのアイコンを読めませんでした: {0}", ex.Message);
            }

            TrayIcon.SetIcons(this, new TrayIcons { tray });
        }

        internal static void ShowMainWindow()
        {
            var window = MainWindow.Instance;
            if (window == null) return;

            window.Show();
            if (window.WindowState == WindowState.Minimized)
                window.WindowState = WindowState.Normal;
            window.Activate();
        }

        // ------------------------------------------------------------------
        // 2 つ目の起動を待つ
        // ------------------------------------------------------------------

        /// <summary>
        /// 2つ目のインスタンスから「ウィンドウを出せ」と言われるのを待つ。
        /// タスクトレイに隠れているときに再度起動されたら、隠れている本体を表に出す。
        /// </summary>
        void StartShowWindowListener()
        {
            showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName);

            var thread = new Thread(() =>
            {
                try
                {
                    while (showWindowEvent.WaitOne())
                    {
                        Dispatcher.UIThread.Invoke(() =>
                        {
                            Console.WriteLine("既に起動しているため、2つ目の起動を弾いてウィンドウを表示します。");
                            ShowMainWindow();
                        });
                    }
                }
                catch (Exception)
                {
                    // 終了時にハンドルが破棄されるとここに来る。何もしない。
                }
            })
            {
                IsBackground = true,
                Name = "SingleInstanceListener",
            };
            thread.Start();
        }

        void Cleanup()
        {
            tray?.Dispose();
            tray = null;

            showWindowEvent?.Dispose();
            if (instanceMutex != null)
            {
                instanceMutex.ReleaseMutex();
                instanceMutex.Dispose();
                instanceMutex = null;
            }
        }
    }
}
