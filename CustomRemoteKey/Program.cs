using Avalonia;
using System;

namespace CustomRemoteKey
{
    /// <summary>
    /// 入口 (Phase 9b)。WPF のときは SDK が生成していたので無かった。
    /// </summary>
    public static class Program
    {
        /// <summary>
        /// <b><c>[STAThread]</c> を外さないこと。</b>
        /// <see cref="Native.AudioEndpoint"/> の COM (IMMDeviceEnumerator) と
        /// <see cref="Native.KeyboardHook"/> の Win32 フックは、
        /// **UI スレッドが STA でメッセージを回している**ことに乗っている。
        /// WPF ではこれが既定だったので意識せずに済んでいた。
        /// </summary>
        [STAThread]
        public static void Main(string[] args) =>
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

        // Avalonia のデザイナからも呼ばれるので、この名前と形のまま置いておく。
        public static AppBuilder BuildAvaloniaApp() =>
            AppBuilder.Configure<App>()
                .UsePlatformDetect()
                .LogToTrace();
    }
}
