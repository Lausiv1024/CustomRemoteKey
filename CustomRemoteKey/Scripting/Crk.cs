using CustomRemoteKey.Behaviours;
using CustomRemoteKey.Native;
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Text;
using System.Threading;

namespace CustomRemoteKey.Scripting
{
    /// <summary>
    /// スクリプトから見える API (Phase 8)。<c>crk</c> がこれ。
    /// 名前をスクリプトに見せているのは <see cref="ScriptApi"/> (Phase 8c-3)。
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

            var keys = VirtualKeys.ParseCombo(combo);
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

        // ------------------------------------------------------------------
        // プラグイン (Phase 10b)
        // ------------------------------------------------------------------

        /// <summary>
        /// プラグインが出している API を受け取る (Phase 10b)。
        ///
        /// <code>
        /// var echo = crk.Use&lt;CrkEcho.IEcho&gt;();
        /// crk.Log(echo.Say("hello"));
        /// </code>
        ///
        /// <para><b>見つからないときは黙って null を返さない。</b>
        /// どの型が要るのかと、今何が入っているのかを書いた例外にする。
        /// 「何も起きない」が一番困る、というのは Phase 8 で引いた線と同じ。</para>
        ///
        /// <para><c>crk.Obs.*</c> のように生やす形は採れない。
        /// <see cref="Crk"/> は本体にコンパイル済みなので、実行時に
        /// プロパティを足せない。型が付いたまま渡せるこの形にしてある
        /// (Goal.md「Phase 10 の仕様」)。</para>
        /// </summary>
        public TService Use<TService>() where TService : class
        {
            ct.ThrowIfCancellationRequested();

            var found = Plugins.PluginLoader.Find(typeof(TService)) as TService;
            if (found != null) return found;

            throw new InvalidOperationException(BuildUseError(typeof(TService)));
        }

        static string BuildUseError(Type wanted)
        {
            var text = new StringBuilder();
            text.AppendFormat("{0} を出しているプラグインがありません。", wanted.FullName);

            var plugins = Plugins.PluginLoader.Plugins;
            var failures = Plugins.PluginLoader.Failures;

            if (plugins.Count == 0 && failures.Count == 0)
            {
                text.Append(" プラグインは 1 つも置かれていません (");
                text.Append(Plugins.PluginLoader.DirectoryPath);
                text.Append(")。");
                return text.ToString();
            }

            if (plugins.Count > 0)
            {
                text.Append(" 読み込めているのは: ");
                text.Append(string.Join(", ", plugins.Select(p => p.Name)));
                text.Append("。");
            }

            // **読み込めなかったものをここで出す。** 欲しいプラグインを置いたのに
            // 読み込めていない、というのが一番ありそうな状況なので。
            foreach (var failure in failures)
                text.AppendFormat(" [{0}] は読み込めていません: {1}", failure.Name, failure.Reason);

            return text.ToString();
        }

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

    }
}
