using CustomRemoteKey.Model;
using CustomRemoteKey.Native;
using CustomRemoteKey.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using System;
using System.IO;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace CustomRemoteKey.Behaviours
{
    /// <summary>
    /// C# スクリプトを走らせる (Phase 8)。
    ///
    /// **持っているのはソースの在り処と制限時間だけ。** コンパイルと実行そのものは
    /// <see cref="ScriptHost"/> にある。ここが引き受けるのは
    /// 「いつコンパイルするか」「重ねて走らせないこと」「打ち切ること」の 3 つ。
    ///
    /// <para>実行モデル (Goal.md「Phase 8 の仕様」):</para>
    /// <list type="bullet">
    /// <item>押す前にコンパイルしておく。押下時はキャッシュを呼ぶだけ。</item>
    /// <item>UI スレッドで走らせない。<c>crk.Sleep(500)</c> で PC が固まらないように。</item>
    /// <item>同じ入口を重ねて走らせない。走っている間の押下は捨てる。</item>
    /// <item>制限時間を超えたら打ち切りを頼む。</item>
    /// </list>
    /// </summary>
    public sealed class ScriptBehaviour : ButtonBehaviour, IDisposable
    {
        public const string KindName = "script";

        [JsonIgnore]
        public override string Kind => KindName;

        string source = "";
        string scriptPath;

        /// <summary>
        /// 設定ファイルの中に持つスクリプト本文。
        /// <see cref="ScriptPath"/> が入っているときは**そちらが優先**され、これは使わない
        /// (書き出す前の中身として残しておく。ファイル指定を消せば戻ってくる)。
        /// </summary>
        public string Source
        {
            get => source;
            set
            {
                if (source == value) return;
                source = value ?? "";
                Invalidate();
            }
        }

        /// <summary>
        /// 外部ファイル (.csx) を読む場合のパス (Phase 8b)。空なら <see cref="Source"/> を使う。
        ///
        /// **相対パスは設定ファイルと同じ場所からたどる。** 設定を別の PC へ
        /// 持っていくときに、スクリプトを一緒に置けば付いてくる。
        ///
        /// 指定するとファイルを見張り、**保存されたら勝手に組み直す**。
        /// エディタで直して保存 → そのまま押せば新しい方が走る。
        /// </summary>
        public string ScriptPath
        {
            get => scriptPath;
            set
            {
                string trimmed = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
                if (scriptPath == trimmed) return;
                scriptPath = trimmed;

                Invalidate();
                ResetWatcher();
            }
        }

        /// <summary>
        /// 実際に読むファイル。<see cref="ScriptPath"/> が空なら null。
        /// </summary>
        [JsonIgnore]
        public string ResolvedPath
        {
            get
            {
                string path = scriptPath;
                if (string.IsNullOrEmpty(path)) return null;

                try
                {
                    return Path.IsPathRooted(path)
                        ? path
                        : Path.Combine(ConfigStore.DirectoryPath, path);
                }
                catch (ArgumentException)
                {
                    // パスとして成立しない文字が入っている。読むときにエラーを出す。
                    return path;
                }
            }
        }

        /// <summary>
        /// ファイルを読み直して組み直したとき。設定 UI の表示を合わせるために使う。
        /// (イベントはシリアライズの対象外なので <c>[JsonIgnore]</c> は要らない。)
        /// </summary>
        public event Action Reloaded;

        /// <summary>
        /// 打ち切りまでの時間 (ミリ秒)。
        ///
        /// 既定の 5 秒は「マクロとしては十分長く、書き間違えたときには十分短い」ところ。
        /// 0 以下が入っていたら既定に戻す (設定ファイルを手で書いたときの保険)。
        /// </summary>
        public int TimeoutMs { get; set; } = DefaultTimeoutMs;

        public const int DefaultTimeoutMs = 5000;

        /// <summary>
        /// 打ち切りを頼んでから、本当に止まったか見届けるまでの猶予。
        /// 実測では差し込んだ確認が数ミリ秒で効くので、1 秒あれば足りる。
        /// </summary>
        const int GraceMs = 1000;

        // ------------------------------------------------------------------
        // コンパイル
        // ------------------------------------------------------------------

        readonly object gate = new object();
        CompiledScript compiled;
        Task<CompiledScript> compiling;

        // 「組んでいる間に書き換わったか」を見るための版数。
        // ソースの文字列を比べる形にすると、外部ファイルのときに比べる相手がない。
        int revision;

        void Invalidate()
        {
            lock (gate)
            {
                revision++;
                compiled = null;
                compiling = null;
            }
        }

        /// <summary>
        /// コンパイル済みのものを返す。まだなら組む。
        /// **同時に呼ばれても 1 回しか組まない。**
        /// </summary>
        public Task<CompiledScript> EnsureCompiledAsync()
        {
            lock (gate)
            {
                if (compiled != null) return Task.FromResult(compiled);
                if (compiling != null) return compiling;

                int snapshot = revision;
                compiling = Task.Run(() =>
                {
                    string error;
                    string text = ReadSource(out error);

                    var result = error != null
                        ? ScriptHost.Failed(error)
                        : ScriptHost.Compile(text);

                    lock (gate)
                    {
                        // 組んでいる間に書き換わっていたら、この結果は採らない。
                        if (revision == snapshot) compiled = result;
                        compiling = null;
                    }
                    return result;
                });
                return compiling;
            }
        }

        /// <summary>設定画面から構文を確かめるとき。組み直しを強制する。</summary>
        public Task<CompiledScript> RecompileAsync()
        {
            Invalidate();
            return EnsureCompiledAsync();
        }

        /// <summary>
        /// 今のソースを読む。読めなければ <paramref name="error"/> に理由を入れて null を返す。
        /// **設定 UI からも呼ぶ** (外部ファイルの中身を見せるため)。
        /// </summary>
        public string ReadSource(out string error)
        {
            error = null;

            string path = ResolvedPath;
            if (path == null) return source;

            // エディタは「一時ファイルに書いて置き換える」ことが多く、
            // 保存直後は掴めなかったり空だったりする。少し待って数回試す。
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    return File.ReadAllText(path);
                }
                catch (FileNotFoundException)
                {
                    error = "スクリプトのファイルがありません: " + path;
                    return null;
                }
                catch (DirectoryNotFoundException)
                {
                    error = "スクリプトのフォルダがありません: " + path;
                    return null;
                }
                catch (IOException) when (attempt < 4)
                {
                    Thread.Sleep(100);
                }
                catch (Exception ex)
                {
                    error = string.Format("スクリプトのファイルを読めません: {0} ({1})", path, ex.Message);
                    return null;
                }
            }
        }

        // ------------------------------------------------------------------
        // 外部ファイルの見張り (Phase 8b)
        // ------------------------------------------------------------------

        FileSystemWatcher watcher;
        Timer reloadDebounce;

        /// <summary>
        /// 保存の通知はまとめて何度も来る (書き込み・サイズ・置き換え)。
        /// 1 回の保存で何度も組み直さないよう、少し待ってからにする。
        /// </summary>
        static readonly TimeSpan ReloadDelay = TimeSpan.FromMilliseconds(300);

        void ResetWatcher()
        {
            lock (gate)
            {
                watcher?.Dispose();
                watcher = null;

                string path = ResolvedPath;
                if (path == null) return;

                try
                {
                    string folder = Path.GetDirectoryName(path);
                    if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                    {
                        // 後からフォルダを作られても気づけない。黙って諦めるより言う。
                        Console.WriteLine("スクリプトのフォルダが無いので見張れません: {0}", folder);
                        return;
                    }

                    // **ファイルではなくフォルダを見張る。** エディタが
                    // 一時ファイルを作って差し替える保存の仕方だと、
                    // ファイル自体を見ている watcher は付いていけない。
                    watcher = new FileSystemWatcher(folder, Path.GetFileName(path))
                    {
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                    };
                    watcher.Changed += OnFileTouched;
                    watcher.Created += OnFileTouched;
                    watcher.Renamed += OnFileTouched;

                    // **消されたときも拾う。** これが無いと、消えた後も
                    // 最後にコンパイルしたものが残り続け、押すと古いエラーが出る
                    // (実機で踏んだ)。保存が「消して作り直す」形のエディタもある。
                    watcher.Deleted += OnFileTouched;
                    watcher.EnableRaisingEvents = true;
                }
                catch (Exception ex)
                {
                    // 見張れなくても致命ではない。押したときに読み直す道は残っている。
                    Console.WriteLine("スクリプトのファイルを見張れません: {0} ({1})", path, ex.Message);
                    watcher = null;
                }
            }
        }

        void OnFileTouched(object sender, FileSystemEventArgs e)
        {
            lock (gate)
            {
                if (reloadDebounce == null)
                    reloadDebounce = new Timer(OnReloadTick, null, ReloadDelay, Timeout.InfiniteTimeSpan);
                else
                    reloadDebounce.Change(ReloadDelay, Timeout.InfiniteTimeSpan);
            }
        }

        async void OnReloadTick(object state)
        {
            try
            {
                Invalidate();
                Console.WriteLine("スクリプトのファイルが変わりました: {0}", ResolvedPath);

                // **ここで組み直しておく。** 押されてからでは間に合わない。
                var result = await EnsureCompiledAsync().ConfigureAwait(false);
                Console.WriteLine(result.Ok
                    ? "組み直しました。"
                    : "組み直しに失敗しました:" + Environment.NewLine + result.Errors);

                Reloaded?.Invoke();
            }
            catch (Exception ex)
            {
                Console.WriteLine("スクリプトの読み直しで例外: {0}", ex.Message);
            }
        }

        // ------------------------------------------------------------------
        // 実行
        // ------------------------------------------------------------------

        // 0 = 押下、1 = 離した。入口ごとに分けてあるのは、押下が走っている最中でも
        // 離したときの後始末は通してやりたいため。
        const int PressSlot = 0;
        const int ReleaseSlot = 1;
        readonly int[] running = new int[2];

        readonly SoundPlayback playback = new SoundPlayback();

        public override void OnPressed() => Fire(null, PressSlot);

        public override void OnReleased() => Fire(null, ReleaseSlot);

        public override void OnPressed(ButtonContext context) => Fire(context, PressSlot);

        public override void OnReleased(ButtonContext context) => Fire(context, ReleaseSlot);

        /// <summary>
        /// 押下 / 離しから呼ぶ。**待たない。**
        /// ここで待つと、BLE の受信を捌いている UI スレッドが止まる。
        /// </summary>
        async void Fire(ButtonContext context, int slot)
        {
            if (!TakeSlot(slot))
            {
                Console.WriteLine("スクリプトがまだ走っています。この{0}は無視しました。",
                    slot == ReleaseSlot ? "離し" : "押下");
                return;
            }

            bool handedOff = false;
            try
            {
                var ready = await EnsureCompiledAsync().ConfigureAwait(false);

                if (!ready.Ok)
                {
                    Console.WriteLine("スクリプトのコンパイルに失敗しました:{0}{1}",
                        Environment.NewLine, ready.Errors);
                    return;
                }

                var script = slot == ReleaseSlot ? ready.Release : ready.Press;

                // OnRelease を書いていなければ、離したときは何もしないのが正しい。
                if (script == null) return;

                // ここから先は RunAsync が枠の始末を持つ。
                handedOff = true;

                string message = await RunAsync(script, context, null, slot).ConfigureAwait(false);
                if (message != null) Console.WriteLine(message);
            }
            catch (Exception ex)
            {
                Console.WriteLine("スクリプトを始められませんでした: {0}", ex.Message);
            }
            finally
            {
                if (!handedOff) FreeSlot(slot);
            }
        }

        /// <summary>
        /// 設定画面の「試しに実行」。出力を文字列で返す。
        /// 押下と同じ枠を使うので、スマホから押されている最中は動かない。
        /// </summary>
        public async Task<string> TestRunAsync(ButtonContext context)
        {
            if (!TakeSlot(PressSlot))
                return "このボタンのスクリプトはまだ走っています。";

            bool handedOff = false;
            try
            {
                var ready = await RecompileAsync().ConfigureAwait(false);
                if (!ready.Ok) return ready.Errors;
                if (ready.Press == null) return "走らせるものがありません。";

                var output = new StringBuilder();
                handedOff = true;

                string message = await RunAsync(ready.Press, context,
                    line => output.AppendLine(line), PressSlot).ConfigureAwait(false);

                if (message != null) output.AppendLine(message);
                return output.Length == 0 ? "実行しました (出力なし)。" : output.ToString().TrimEnd();
            }
            finally
            {
                if (!handedOff) FreeSlot(PressSlot);
            }
        }

        /// <summary>
        /// 実際に走らせる。伝えたいことがあれば文字列で返す (無ければ null)。
        /// <paramref name="slot"/> の枠は**この中で必ず一度だけ**空ける。
        ///
        /// <para><b>スレッドは殺せない。頼んで抜けてもらう。</b>
        /// .NET Core に <c>Thread.Abort</c> は無い (呼ぶと
        /// PlatformNotSupportedException)。打ち切りを見る場所は 2 つあって、
        /// <c>crk</c> のメソッドの頭と、<see cref="Scripting.LoopGuard"/> が
        /// ループの本体の頭に差し込んだ <c>ScriptGuard.Tick()</c>。
        /// これで <c>while(true){n++;}</c> も止まる。
        /// <b>残る抜けは <c>goto</c> で組んだループと無限再帰。</b>
        /// そのときは枠を空けないままにして、そのボタンを黙らせる
        /// (アプリ全体は生きたままにできる)。</para>
        /// </summary>
        async Task<string> RunAsync(Script<object> script, ButtonContext context,
                                    Action<string> sink, int slot)
        {
            var cts = new CancellationTokenSource();
            var crk = new Crk(context, playback, cts.Token, sink);

            // ConfigureAwait(false) を挟んでも、Task.Run にしないと
            // 最初の同期部分が呼び出し元 (UI スレッド) で走ってしまう。
            var work = Task.Run(() => ScriptHost.RunAsync(script, crk, cts.Token));

            int timeout = TimeoutMs > 0 ? TimeoutMs : DefaultTimeoutMs;
            var finished = await Task.WhenAny(work, Task.Delay(timeout)).ConfigureAwait(false);

            if (finished == work)
            {
                cts.Dispose();
                FreeSlot(slot);
                return Describe(work);
            }

            // 間に合わなかった。打ち切りを頼む。
            ScriptGuard.BeginCancel();
            cts.Cancel();

            // **効いたかどうかまで見てから返す。** 差し込んだ確認のおかげで
            // ふつうは数ミリ秒で死ぬので、「頼みました」で終わらせると
            // 止まったのか止まっていないのか分からない報告になる。
            var stopped = await Task.WhenAny(work, Task.Delay(GraceMs)).ConfigureAwait(false);
            if (stopped == work)
            {
                ScriptGuard.EndCancel();
                cts.Dispose();
                FreeSlot(slot);
                return string.Format("スクリプトが {0} ミリ秒を超えたので打ち切りました。", timeout);
            }

            // 打ち切りの届かないループ (goto で組んだものなど)。待つのはやめる。
            // 本当に終わったところで枠を空ける。終わらなければ空かない
            // = このボタンだけ黙る。アプリは生きたままにできる。
            _ = work.ContinueWith(t =>
            {
                ScriptGuard.EndCancel();
                cts.Dispose();
                FreeSlot(slot);

                string message = Describe(t);
                if (message != null) Console.WriteLine(message);
            }, TaskScheduler.Default);

            return string.Format(
                "スクリプトが {0} ミリ秒を超えました。打ち切りを頼みましたが、まだ止まりません"
                + " (goto で組んだループや無限再帰はここまで届きません)。", timeout);
        }

        bool TakeSlot(int slot) =>
            Interlocked.CompareExchange(ref running[slot], 1, 0) == 0;

        void FreeSlot(int slot) => Volatile.Write(ref running[slot], 0);

        /// <summary>
        /// 終わり方を読める形にする。正常なら null。
        /// **例外を握り潰さない。** 黙って何も起きないのが一番困る (Phase 7 と同じ方針)。
        /// </summary>
        static string Describe(Task task)
        {
            if (task.IsCanceled) return "スクリプトを中断しました。";
            if (!task.IsFaulted) return null;

            var ex = task.Exception?.GetBaseException();
            if (ex is OperationCanceledException) return "スクリプトを中断しました。";
            return string.Format("スクリプトで例外: {0}: {1}", ex?.GetType().Name, ex?.Message);
        }

        public void Dispose()
        {
            lock (gate)
            {
                watcher?.Dispose();
                watcher = null;
                reloadDebounce?.Dispose();
                reloadDebounce = null;
            }
            playback.Dispose();
        }
    }
}
