using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using System;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CustomRemoteKey.Scripting
{
    /// <summary>
    /// スクリプトから本体に頼む処理 (Phase 8)。MainWindow が実装する。
    ///
    /// **UI の型を出さない。** ここに WPF の型が 1 つでも入ると、
    /// Phase 9 の Avalonia 移行でスクリプト層まで巻き込まれる
    /// (プラグインの契約で「UI の型を渡さない」と決めたのと同じ理由)。
    /// </summary>
    public interface IScriptHost
    {
        /// <summary>
        /// スマホの面を切り替える (0 始まり)。**指定したデバイスにだけ送る。**
        /// </summary>
        void SwitchPhoneProfile(Guid deviceId, int profile);

        /// <summary>COM が絡む処理を UI スレッドで走らせる。</summary>
        T OnUiThread<T>(Func<T> func);
    }

    /// <summary>
    /// コンパイル済みのスクリプト 1 本ぶん。
    /// </summary>
    public sealed class CompiledScript
    {
        /// <summary>押したときに走らせるもの。エラーなら null。</summary>
        public Script<object> Press { get; internal set; }

        /// <summary><c>OnRelease</c> が定義されていればそれ。無ければ null。</summary>
        public Script<object> Release { get; internal set; }

        /// <summary>コンパイルエラー。無ければ null。</summary>
        public string Errors { get; internal set; }

        /// <summary><c>OnPress</c> / <c>OnRelease</c> を見つけたか (UI の説明用)。</summary>
        public bool HasEntryPoints { get; internal set; }

        public bool Ok => Errors == null;
    }

    /// <summary>
    /// スクリプトのコンパイルと実行 (Phase 8)。
    ///
    /// **押した瞬間にコンパイルしない。** Roslyn の初回コンパイルは数百 ms〜数秒
    /// かかるので、設定を読み込んだ時点で先に済ませてデリゲートを持っておく。
    /// マクロパッドとしての値打ちは押してから動くまでの速さにあるので、
    /// ここを守れないと機能ごと意味がなくなる。
    /// </summary>
    public static class ScriptHost
    {
        /// <summary>本体。MainWindow が起動時に自分を入れる。</summary>
        public static IScriptHost Host { get; set; }

        /// <summary>
        /// スクリプトから見えるアセンブリ。
        ///
        /// 本体のアセンブリも入れてある。<see cref="ScriptApi"/> と
        /// <see cref="Crk"/> を解決するために要り、ついでにスクリプトから
        /// <c>CustomRemoteKey.*</c> を直に触れる。
        /// **サンドボックスは無い**という前提と矛盾しない (Goal.md 参照)。
        ///
        /// <b>エディタの補完もこれを引く</b> (<see cref="ScriptEditorHost"/>)。
        /// 片方だけ足すと**「補完に出るのに走らせるとエラー」**になるので、
        /// 1 か所に置いてある。
        /// </summary>
        internal static System.Reflection.Assembly[] ReferencedAssemblies =>
            PluginAssemblies.Length == 0 ? BuiltIn : BuiltIn.Concat(PluginAssemblies).ToArray();

        /// <summary>
        /// プラグインの dll (Phase 10b)。
        ///
        /// **これを足さないと `crk.Use&lt;IEcho&gt;()` の型が解決できない。**
        /// 走らせる方だけでなく<b>エディタの補完も同じものを引く</b>ので、
        /// 1 か所に置いてある (8c-2 でそう決めた)。
        ///
        /// 起動時に <c>PluginLoader.LoadAll</c> が済んでから読まれる。
        /// スクリプトの組み立て (<c>PrecompileScripts</c>) より前なので間に合う。
        /// </summary>
        static System.Reflection.Assembly[] PluginAssemblies =>
            Plugins.PluginLoader.Plugins.Select(p => p.Assembly).ToArray();

        static readonly System.Reflection.Assembly[] BuiltIn =
        {
            typeof(object).Assembly,
            typeof(Enumerable).Assembly,
            typeof(System.Net.Http.HttpClient).Assembly,
            typeof(System.Diagnostics.Process).Assembly,
            typeof(System.Text.Json.JsonSerializer).Assembly,
            typeof(ScriptHost).Assembly,

            // **System.Runtime を忘れない。**
            // typeof(object).Assembly は System.Private.CoreLib であって、
            // System.Linq.dll などが名乗っている参照先は System.Runtime。
            // これが無いと、実行時は Roslyn の既定の参照に助けられて通るのに、
            // **エディタ側だけ Enumerable が解決できない**
            // (8c-2 で実際に踏んだ。List<T> は通るのに .Where() だけ波線が出る)。
            // 型を持たない facade なので typeof では引けず、名前で読む。
            System.Reflection.Assembly.Load(new System.Reflection.AssemblyName("System.Runtime")),
        };

        /// <summary>既定の using。理由は <see cref="ReferencedAssemblies"/> と同じ。</summary>
        internal static readonly string[] Imports =
        {
            "System",
            "System.Collections.Generic",
            "System.Linq",
            "System.Text",
            "System.IO",
            "System.Threading",
            "System.Threading.Tasks",
            "System.Text.Json",
            "CustomRemoteKey.Scripting",

            // **名前空間ではなく型。** 型を書くと Roslyn は using static として
            // 扱うので、ScriptApi の静的プロパティ crk が裸の名前で見える
            // (Phase 8c-3)。これが globals の代わり。**この 1 行が
            // エディタと走らせる方の両方に効く**のがこの形の値打ち。
            "CustomRemoteKey.Scripting.ScriptApi",
        };

        static ScriptOptions options;

        /// <summary>
        /// <c>AddReferences</c> であって <c>WithReferences</c> ではない。
        /// 後者だと Roslyn が既定で入れる実行環境のアセンブリまで消えて、
        /// <c>int</c> すら解決できなくなる。
        ///
        /// <para><b>1 度組んだら固定する。</b>プラグインは起動時にしか
        /// 読み込まれないので、後から増えることはない (Phase 10a)。</para>
        /// </summary>
        static ScriptOptions Options
        {
            get
            {
                if (options != null) return options;

                // **プラグインの読み込みより後でなければならない** (Phase 10b)。
                // 先に組んでしまうと、プラグインの型がスクリプトから見えないまま
                // 固定される。黙って見えなくなるのが一番困るので、言う。
                if (!Plugins.PluginLoader.Loaded)
                {
                    Console.WriteLine("スクリプトの土台をプラグインより先に組みました。"
                        + " プラグインの API はスクリプトから見えません"
                        + " (MainWindow の呼ぶ順番を確かめてください)。");
                }

                return options = ScriptOptions.Default
                    .AddReferences(ReferencedAssemblies)
                    .AddImports(Imports);
            }
        }

        /// <summary>
        /// コンパイルまで行き着かなかったとき (ファイルが読めないなど) の結果。
        /// 押下時の扱いをコンパイルエラーと揃えるために、同じ形で返す。
        /// </summary>
        public static CompiledScript Failed(string message) =>
            new CompiledScript { Errors = message };

        /// <summary>
        /// コンパイルする。**重いので呼ぶ側がスレッドプールへ逃がすこと。**
        /// </summary>
        public static CompiledScript Compile(string source)
        {
            var result = new CompiledScript();

            if (string.IsNullOrWhiteSpace(source))
            {
                // 空でもエラーにはしない。割り当てた直後がこの状態になる。
                result.Press = CSharpScript.Create<object>("", Options);
                return result;
            }

            try
            {
                var body = CSharpScript.Create<object>(source, Options);

                // **診断は書き換える前のソースから採る。** ユーザーが見ている
                // 文字列と行番号を食い違わせないため (Goal.md「暴走を止める」)。
                string errors = Format(body.Compile());
                if (errors != null)
                {
                    result.Errors = errors;
                    return result;
                }

                // 走らせるのは、ループに打ち切りの確認を差し込んだ方。
                body = Guarded(source, body);

                // OnPress / OnRelease が書いてあればそれを呼ぶ。
                result.Press = FindEntryPoint(body, "OnPress");
                result.Release = FindEntryPoint(body, "OnRelease");
                result.HasEntryPoints = result.Press != null || result.Release != null;

                // 無ければ本文そのものが押下時の処理。
                if (result.Press == null) result.Press = body;
                return result;
            }
            catch (CompilationErrorException ex)
            {
                result.Errors = string.Join(Environment.NewLine, ex.Diagnostics);
                return result;
            }
            catch (Exception ex)
            {
                result.Errors = ex.Message;
                return result;
            }
        }

        /// <summary>
        /// ループに打ち切りの確認を差し込んだものを返す
        /// (<see cref="LoopGuard"/>、Phase 8c)。
        ///
        /// ループが無ければ <paramref name="original"/> をそのまま返すので、
        /// **ループを書いていないスクリプトは 2 度コンパイルしない。**
        ///
        /// 差し込んだ方がコンパイルできなかったときは、元の方で走らせる。
        /// 打ち切れなくなるだけで、動くものが動かなくなるよりましなので。
        /// </summary>
        static Script<object> Guarded(string source, Script<object> original)
        {
            string injected;
            try
            {
                injected = LoopGuard.Inject(source);
            }
            catch (Exception ex)
            {
                Console.WriteLine("スクリプトに打ち切りを差し込めませんでした: {0}", ex.Message);
                return original;
            }

            if (ReferenceEquals(injected, source)) return original;

            var guarded = CSharpScript.Create<object>(injected, Options);

            string errors = Format(guarded.Compile());
            if (errors == null) return guarded;

            Console.WriteLine("打ち切りを差し込んだ方がコンパイルできないので、元のまま走らせます:{0}{1}",
                Environment.NewLine, errors);
            return original;
        }

        /// <summary>
        /// <paramref name="name"/> という名前のメソッドが定義されているなら、
        /// それを呼ぶだけの継続を返す。無ければ null。
        ///
        /// **名前をテキストで探さない。** 正規表現でメソッド宣言を見つけようとすると、
        /// コメントや文字列の中の <c>OnPress</c> を拾って壊れる。
        /// 呼ぶ式を実際にコンパイルしてみて、通るかどうかで判定する
        /// (どのみち押す前に済ませる処理なので、遅くても困らない)。
        ///
        /// 2 通り試すのは戻り値のため。<c>async Task OnPress()</c> なら
        /// <c>return</c> して Task を受け取り、<c>void OnPress()</c> なら受け取れない。
        /// </summary>
        static Script<object> FindEntryPoint(Script<object> body, string name)
        {
            foreach (string call in new[] { "return " + name + "();", name + "();" })
            {
                var candidate = body.ContinueWith<object>(call, Options);
                if (Format(candidate.Compile()) == null) return candidate;
            }
            return null;
        }

        /// <summary>エラーだけを読める形にまとめる。1 つも無ければ null。</summary>
        static string Format(System.Collections.Immutable.ImmutableArray<Diagnostic> diagnostics)
        {
            var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            if (errors.Count == 0) return null;

            var text = new StringBuilder();
            foreach (var error in errors)
            {
                // 行番号は 0 始まりで返るので、エディタと同じ 1 始まりに直す。
                int line = error.Location.GetLineSpan().StartLinePosition.Line + 1;
                text.AppendFormat("{0} 行目: {1}", line, error.GetMessage()).AppendLine();
            }
            return text.ToString().TrimEnd();
        }

        /// <summary>
        /// 走らせる。**呼ぶ側は UI スレッドで待たないこと。**
        ///
        /// スクリプトが <c>async Task OnPress()</c> だった場合、
        /// 本体の戻り値が Task になるので、それも待つ。ここを忘れると
        /// 「await したのに終わる前に返ってくる」状態になる。
        /// </summary>
        public static async Task RunAsync(Script<object> script, Crk crk, CancellationToken ct)
        {
            // スクリプトの中の crk がこれになる (Phase 8c-3)。globals は渡さない。
            ScriptApi.Enter(crk);

            // ループに差し込んだ ScriptGuard.Tick() がこれを見る。
            ScriptGuard.Enter(ct);

            // どちらも AsyncLocal なので、ここが Task.Run の中である限り
            // 呼び出し元には漏れず、同時に走る別のスクリプトとも混ざらない。
            var state = await script.RunAsync(cancellationToken: ct).ConfigureAwait(false);

            if (state.ReturnValue is Task returned)
                await returned.ConfigureAwait(false);
        }

        /// <summary>
        /// Roslyn を暖めておく。
        ///
        /// 初回だけ数秒かかることがある (アセンブリの読み込みと解析器の初期化)。
        /// スクリプトを 1 つも割り当てていない人に払わせる必要は無いので、
        /// **設定の中にスクリプトがあるときだけ**呼ぶこと。
        /// </summary>
        public static void Warmup()
        {
            // ループを 1 つ入れてある。構文木の書き換えと 2 度目のコンパイルまで
            // 暖めておかないと、最初のループつきスクリプトがそのぶん待たされる。
            try { Compile("for (int i = 0; i < 1; i++) crk.Log(i);"); }
            catch { }
        }
    }
}
