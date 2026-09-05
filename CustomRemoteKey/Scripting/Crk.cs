using CustomRemoteKey.Behaviours;
using CustomRemoteKey.Native;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace CustomRemoteKey.Scripting
{
    /// <summary>
    /// スクリプトから見える API (Phase 8)。globals の <c>crk</c> がこれ。
    ///
    /// **中身のほとんどは Phase 6〜7 で作ったものの呼び直し。**
    /// 新しく書いたのは <see cref="Http"/> と <see cref="Store"/> だけ。
    ///
    /// ここは Behaviour 層と同じく **UI フレームワークに依存しない**。
    /// UI スレッドが要る処理 (音量の COM、スマホへの通知) は
    /// <see cref="IScriptHost"/> 越しに本体へ投げる。
    ///
    /// **すべての公開メソッドは頭で <see cref="CancellationToken"/> を見る。**
    /// これが打ち切りを見る 1 つ目の場所。もう 1 つは
    /// <see cref="LoopGuard"/> がループの本体に差し込む <c>ScriptGuard.Tick()</c> で、
    /// crk を一度も呼ばないループはそちらで止まる
    /// (Goal.md「暴走したスクリプトを止める (Phase 8c)」)。
    /// </summary>
    public sealed class Crk
    {
        readonly CancellationToken ct;
        readonly ButtonContext button;
        readonly SoundPlayback playback;
        readonly Action<string> sink;

        internal Crk(ButtonContext button, SoundPlayback playback,
                     CancellationToken ct, Action<string> sink)
        {
            this.button = button;
            this.playback = playback;
            this.ct = ct;
            this.sink = sink;
            Http = new CrkHttp(ct);
        }

        /// <summary>押した相手とボタン。設定画面の「試しに実行」からだと null のことがある。</summary>
        public ButtonContext Button => button;

        /// <summary>
        /// 打ち切りの合図。長い処理を自分で書くときは、これを見て抜けること。
        /// </summary>
        public CancellationToken Cancelled => ct;

        // ------------------------------------------------------------------
        // 入力
        // ------------------------------------------------------------------

        /// <summary>
        /// ホットキーを 1 回叩く。<c>"ctrl+shift+s"</c> のように書く。
        /// 修飾は ctrl / shift / alt / win。押して離すところまでやる。
        /// </summary>
        public void Key(string combo)
        {
            ct.ThrowIfCancellationRequested();

            var keys = ParseCombo(combo);
            if (keys.Count == 0)
            {
                Log("キーの指定が読めません: " + combo);
                return;
            }

            // 押した順の逆で離す。修飾キーが先に離れると本体キーが素で入る。
            foreach (int vk in keys) WinAPI.KeyDown(vk);
            for (int i = keys.Count - 1; i >= 0; i--) WinAPI.KeyUp(keys[i]);
        }

        /// <summary>
        /// 文字列をキー入力として流す。Phase 7 の <c>WinAPI.SendText</c> そのまま。
        /// キーボードの配列に依らず、改行は Enter になる。
        /// </summary>
        public void Text(string text)
        {
            ct.ThrowIfCancellationRequested();
            WinAPI.SendText(text);
        }

        // ------------------------------------------------------------------
        // 待つ
        // ------------------------------------------------------------------

        /// <summary>
        /// 待つ。**打ち切られたら例外で抜ける。**
        /// <c>Thread.Sleep</c> を書くとタイムアウトが効かなくなるので、必ずこちらを使う。
        /// </summary>
        public void Sleep(int milliseconds)
        {
            ct.ThrowIfCancellationRequested();
            if (milliseconds <= 0) return;

            // 打ち切りが来たら WaitOne が true を返す。
            if (ct.WaitHandle.WaitOne(milliseconds))
                throw new OperationCanceledException(ct);
        }

        // ------------------------------------------------------------------
        // 起動 / 音
        // ------------------------------------------------------------------

        /// <summary>
        /// アプリ・文書・フォルダ・URL を開く。Phase 7 の LaunchBehaviour と同じ経路。
        /// </summary>
        public bool Launch(string target, string arguments = null, string workingDirectory = null)
        {
            ct.ThrowIfCancellationRequested();
            return new LaunchBehaviour
            {
                Target = target,
                Arguments = arguments,
                WorkingDirectory = workingDirectory,
            }.Launch();
        }

        /// <summary>
        /// 音を鳴らす。**PC のスピーカーから鳴る** (スマホではない)。
        /// 同じボタンのスクリプトから続けて呼ぶと頭から鳴らし直す。
        /// </summary>
        public void Sound(string path, int volume = 100)
        {
            ct.ThrowIfCancellationRequested();
            playback.Play(path, volume);
        }

        // ------------------------------------------------------------------
        // 面 / 音量
        // ------------------------------------------------------------------

        /// <summary>
        /// スマホの面を切り替える (1 始まり。PC とスマホの画面の表示に合わせてある)。
        ///
        /// **押した相手にだけ送る。** 誰が押したか分からないとき
        /// (設定画面の試し実行など) は何もしない。
        /// </summary>
        public void Profile(int number)
        {
            ct.ThrowIfCancellationRequested();

            if (button == null)
            {
                Log("誰が押したか分からないので、面の切り替えはできません。");
                return;
            }

            var host = ScriptHost.Host;
            if (host == null) return;
            host.SwitchPhoneProfile(button.DeviceId, number - 1);
        }

        /// <summary>今のマスター音量 (0〜100)。取れなければ -1。</summary>
        public int Volume()
        {
            ct.ThrowIfCancellationRequested();

            float? level = OnHost(() => AudioEndpoint.GetMasterVolume());
            return level.HasValue ? (int)Math.Round(level.Value * 100) : -1;
        }

        /// <summary>マスター音量を設定する (0〜100)。</summary>
        public void Volume(int percent)
        {
            ct.ThrowIfCancellationRequested();

            float level = Math.Clamp(percent, 0, 100) / 100f;
            OnHost(() => AudioEndpoint.SetMasterVolume(level));
        }

        /// <summary>
        /// COM が絡む処理を本体の UI スレッドで走らせる。
        /// <c>AudioEndpoint</c> は「呼び出しは UI スレッドから」という前提で
        /// 書いてあるので、スクリプトのスレッドから直接叩かない。
        /// </summary>
        static T OnHost<T>(Func<T> func)
        {
            var host = ScriptHost.Host;
            return host == null ? func() : host.OnUiThread(func);
        }

        // ------------------------------------------------------------------
        // HTTP / 状態 / ログ
        // ------------------------------------------------------------------

        /// <summary>
        /// HTTP。**「他アプリ連携」の実体はほぼこれ**
        /// (OBS・Discord・Home Assistant はどれも HTTP か WebSocket)。
        /// </summary>
        public CrkHttp Http { get; }

        /// <summary>
        /// 実行をまたいで残る入れ物。トグル系のマクロに要る。
        ///
        /// **全スクリプトで共有し、ディスクには保存しない** (アプリを閉じると消える)。
        /// 共有にしてあるのは「ボタン A で点けてボタン B で消す」を書けるようにするため。
        /// ぶつかるのが嫌なら自分でキーに接頭辞を付ける。
        /// </summary>
        public ConcurrentDictionary<string, object> Store => SharedStore;

        internal static readonly ConcurrentDictionary<string, object> SharedStore =
            new ConcurrentDictionary<string, object>();

        /// <summary>
        /// ログに出す。設定画面の「試しに実行」では出力欄にも出る。
        /// **黙って何も起きないのが一番困る**ので、詰まったらまずこれを挟む。
        /// </summary>
        public void Log(object message)
        {
            string text = message?.ToString() ?? "null";
            Console.WriteLine("[script] {0}", text);
            sink?.Invoke(text);
        }

        // ------------------------------------------------------------------
        // "ctrl+shift+s" を仮想キーコードに直す
        // ------------------------------------------------------------------

        // KeysConverter (WinForms) は使わない。あれを持ち込むと Phase 9 の
        // Avalonia 移行でこの層まで巻き込まれる (今は Views 側だけに閉じてある依存)。
        static readonly Dictionary<string, int> Named = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            { "ctrl", 0xA2 }, { "control", 0xA2 },
            { "shift", 0xA0 },
            { "alt", 0xA4 }, { "menu", 0xA4 },
            { "win", 0x5B }, { "windows", 0x5B }, { "meta", 0x5B },

            { "enter", 0x0D }, { "return", 0x0D },
            { "tab", 0x09 }, { "esc", 0x1B }, { "escape", 0x1B },
            { "space", 0x20 }, { "back", 0x08 }, { "backspace", 0x08 },
            { "delete", 0x2E }, { "del", 0x2E }, { "insert", 0x2D },
            { "home", 0x24 }, { "end", 0x23 },
            { "pageup", 0x21 }, { "pagedown", 0x22 },
            { "left", 0x25 }, { "up", 0x26 }, { "right", 0x27 }, { "down", 0x28 },
            { "printscreen", 0x2C }, { "capslock", 0x14 },
        };

        /// <summary>
        /// 押す順に並んだ仮想キーコード。読めなければ空。
        /// </summary>
        static List<int> ParseCombo(string combo)
        {
            var result = new List<int>();
            if (string.IsNullOrWhiteSpace(combo)) return result;

            foreach (string raw in combo.Split('+'))
            {
                string part = raw.Trim();
                if (part.Length == 0) continue;

                int vk = ToVirtualKey(part);
                if (vk == 0) return new List<int>();   // 1 つでも読めなければ全部捨てる
                result.Add(vk);
            }
            return result;
        }

        static int ToVirtualKey(string part)
        {
            if (Named.TryGetValue(part, out int named)) return named;

            // A〜Z / 0〜9 はそのまま仮想キーコードになる。
            if (part.Length == 1)
            {
                char c = char.ToUpperInvariant(part[0]);
                if (c >= 'A' && c <= 'Z') return c;
                if (c >= '0' && c <= '9') return c;
            }

            // F1〜F24
            if (part.Length >= 2 && (part[0] == 'F' || part[0] == 'f')
                && int.TryParse(part.Substring(1), out int n)
                && n >= 1 && n <= 24)
                return 0x6F + n;

            return 0;
        }
    }
}
