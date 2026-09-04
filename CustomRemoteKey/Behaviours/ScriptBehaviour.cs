using CustomRemoteKey.Native;
using CustomRemoteKey.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using System;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace CustomRemoteKey.Behaviours
{
    /// <summary>
    /// C# スクリプトを走らせる (Phase 8)。
    ///
    /// **持っているのはソースと制限時間だけ。** コンパイルと実行そのものは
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

        /// <summary>
        /// スクリプト本文。
        ///
        /// **設定ファイルに直接持つ。** 外部の .csx を参照する形にすると
        /// 好きなエディタで書ける代わりに、設定を別の PC へ持っていったときに
        /// 中身が付いてこない。まずは設定ごと持ち運べる方を採る
        /// (後から参照方式を足すのは、プロパティを 1 つ増やすだけで済む)。
        /// </summary>
        public string Source
        {
            get => source;
            set
            {
                if (source == value) return;
                source = value ?? "";

                // 書き換わったらキャッシュは捨てる。次に要るときに組み直す。
                lock (gate) { compiled = null; compiling = null; }
            }
        }

        /// <summary>
        /// 打ち切りまでの時間 (ミリ秒)。
        ///
        /// 既定の 5 秒は「マクロとしては十分長く、書き間違えたときには十分短い」ところ。
        /// 0 以下が入っていたら既定に戻す (設定ファイルを手で書いたときの保険)。
        /// </summary>
        public int TimeoutMs { get; set; } = DefaultTimeoutMs;

        public const int DefaultTimeoutMs = 5000;

        // ------------------------------------------------------------------
        // コンパイル
        // ------------------------------------------------------------------

        readonly object gate = new object();
        CompiledScript compiled;
        Task<CompiledScript> compiling;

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

                string snapshot = source;
                compiling = Task.Run(() =>
                {
                    var result = ScriptHost.Compile(snapshot);
                    lock (gate)
                    {
                        // 組んでいる間に書き換わっていたら、この結果は採らない。
                        if (source == snapshot) compiled = result;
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
            lock (gate) { compiled = null; compiling = null; }
            return EnsureCompiledAsync();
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
        /// <para><b>制限時間を過ぎても、走っているスレッドは殺せない。</b>
        /// .NET Core に <c>Thread.Abort</c> は無い (呼ぶと
        /// PlatformNotSupportedException)。できるのは打ち切りを頼むことだけで、
        /// <c>crk</c> のメソッドはどれも頭でそれを見るので、crk を呼ぶスクリプトは
        /// 次の呼び出しで死ぬ。<b>crk を一度も呼ばないループだけは止まらない。</b>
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

            // 間に合わなかった。打ち切りを頼んで、待つのはやめる。
            cts.Cancel();

            // 本当に終わったところで枠を空ける。終わらなければ空かない。
            _ = work.ContinueWith(t =>
            {
                cts.Dispose();
                FreeSlot(slot);

                string message = Describe(t);
                if (message != null) Console.WriteLine(message);
            }, TaskScheduler.Default);

            return string.Format("スクリプトが {0} ミリ秒を超えたので中断を頼みました。", timeout);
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

        public void Dispose() => playback.Dispose();
    }
}
