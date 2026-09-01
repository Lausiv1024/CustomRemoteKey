using System;
using System.Threading;
using System.Windows;

namespace CustomRemoteKey
{
    /// <summary>
    /// App.xaml の相互作用ロジック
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

        protected override void OnStartup(StartupEventArgs e)
        {
            instanceMutex = new Mutex(true, MutexName, out bool isFirstInstance);

            if (!isFirstInstance)
            {
                // 既に起動しているので、そちらのウィンドウを出させて自分は終了する
                if (EventWaitHandle.TryOpenExisting(ShowWindowEventName, out var existing))
                {
                    existing.Set();
                    existing.Dispose();
                }

                instanceMutex.Dispose();
                instanceMutex = null;
                Shutdown();
                return;
            }

            StartShowWindowListener();
            base.OnStartup(e);

            // StartupUri ではなくここで生成する。StartupUri のままだと、
            // 2つ目のインスタンスで Shutdown を呼んでもウィンドウが作られてしまい、
            // GATT サーバまで起動してしまう。
            new MainWindow();
        }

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
                        Dispatcher.Invoke(() =>
                        {
                            Console.WriteLine("既に起動しているため、2つ目の起動を弾いてウィンドウを表示します。");

                            var window = MainWindow;
                            if (window == null) return;

                            window.Show();
                            if (window.WindowState == WindowState.Minimized)
                                window.WindowState = WindowState.Normal;
                            window.Activate();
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

        protected override void OnExit(ExitEventArgs e)
        {
            showWindowEvent?.Dispose();
            if (instanceMutex != null)
            {
                instanceMutex.ReleaseMutex();
                instanceMutex.Dispose();
            }
            base.OnExit(e);
        }
    }
}
