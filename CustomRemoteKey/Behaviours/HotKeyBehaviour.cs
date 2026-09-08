using System;
using System.Text.Json.Serialization;

namespace CustomRemoteKey.Behaviours
{
    /// <summary>
    /// ホットキー入力。押している間はキーリピートする。
    ///
    /// 旧 InputHotKey から UI (Button / TextBlock) と WPF の DispatcherTimer を取り除き、
    /// シリアライズ可能な POCO にしたもの。設定UIは HotKeyBehaviourView が持つ。
    /// </summary>
    public sealed class HotKeyBehaviour : ButtonBehaviour, IDisposable
    {
        public const string KindName = "hotkey";

        [JsonIgnore]
        public override string Kind => KindName;

        // 修飾キーの仮想キーコード。System.Windows.Forms.Keys と同じ値だが、
        // データ層から UI フレームワークへの依存を切るために定数で持つ。
        const int VkLWin = 0x5B;
        const int VkLShift = 0xA0;
        const int VkLControl = 0xA2;
        const int VkLMenu = 0xA4;

        /// <summary>
        /// 連打が始まるまでの待ち時間。ここが短いと、短くタップしたつもりでも
        /// 複数文字が入力されてしまう。Windows のキーリピートに倣って間を空ける。
        /// </summary>
        static readonly TimeSpan RepeatDelay = TimeSpan.FromMilliseconds(400);

        /// <summary>連打の間隔。毎秒約30回。</summary>
        static readonly TimeSpan RepeatInterval = TimeSpan.FromMilliseconds(33);

        public bool HasWin { get; set; }
        public bool HasShift { get; set; }
        public bool HasCtrl { get; set; }
        public bool HasAlt { get; set; }
        public int Key { get; set; }
        /// <summary>同じ仮想キーコードを持つ通常 Enter とテンキー Enter などを区別する。</summary>
        public bool IsExtendedKey { get; set; }

        // 押下状態とリピートタイマーは、BLE のスレッドとタイマースレッドの両方から
        // 触られる。lock で完全に直列化しておかないと、KeyUp の後に KeyDown が
        // 飛んでキーが押しっぱなしになる。
        readonly object gate = new object();
        System.Threading.Timer repeatTimer;
        bool isPressed;

        [JsonIgnore]
        public bool IsPressed { get { lock (gate) return isPressed; } }

        public override void OnPressed()
        {
            lock (gate)
            {
                // press が重複して届いても二重に押さない
                if (isPressed) return;
                isPressed = true;

                SimulateKeyDown();
                if (Native.HotKeyCatalog.IsRepeatable(Key))
                    repeatTimer = new System.Threading.Timer(OnRepeatTick, null, RepeatDelay, RepeatInterval);
            }
        }

        public override void OnReleased()
        {
            lock (gate)
            {
                // ウォッチドッグによる強制解除の後に実際の release が届くことがある。
                // スマホ側は release を二重送信するので、ここは冪等にしておく。
                if (!isPressed) return;
                isPressed = false;

                repeatTimer?.Dispose();
                repeatTimer = null;

                SimulateKeyUp();
            }
        }

        void OnRepeatTick(object state)
        {
            lock (gate)
            {
                // Dispose 後に走り出したコールバックを捨てる
                if (!isPressed) return;
                SimulateKeyDown();
            }
        }

        void SimulateKeyDown()
        {
            if (HasWin) WinAPI.KeyDown(VkLWin);
            if (HasCtrl) WinAPI.KeyDown(VkLControl);
            if (HasShift) WinAPI.KeyDown(VkLShift);
            if (HasAlt) WinAPI.KeyDown(VkLMenu);
            if (Key != 0) WinAPI.KeyDown(Key, IsExtendedKey);
        }

        void SimulateKeyUp()
        {
            if (HasWin) WinAPI.KeyUp(VkLWin);
            if (HasCtrl) WinAPI.KeyUp(VkLControl);
            if (HasShift) WinAPI.KeyUp(VkLShift);
            if (HasAlt) WinAPI.KeyUp(VkLMenu);
            if (Key != 0) WinAPI.KeyUp(Key, IsExtendedKey);
        }

        /// <summary>設定変更で押下状態をリセットする。</summary>
        public void Clear()
        {
            HasWin = HasShift = HasCtrl = HasAlt = false;
            Key = 0;
            IsExtendedKey = false;
        }

        public void Dispose() => OnReleased();
    }
}
