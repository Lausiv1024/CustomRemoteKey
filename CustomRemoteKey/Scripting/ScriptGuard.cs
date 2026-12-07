using System.Runtime.CompilerServices;
using System.Threading;

namespace CustomRemoteKey.Scripting
{
    /// <summary>
    /// 暴走したスクリプトを止めるための受け口 (Phase 8c)。
    ///
    /// <para><see cref="LoopGuard"/> が <c>while</c> / <c>for</c> / <c>foreach</c> /
    /// <c>do</c> の本体の頭に <see cref="Tick"/> の呼び出しを差し込む。これで
    /// <c>while(true){n++;}</c> のように <c>crk</c> を一度も呼ばないループも
    /// 打ち切れるようになる。</para>
    ///
    /// <para><b>なぜ <c>crk.Cancelled</c> を直に見ないのか。</b>
    /// 差し込む先はスクリプトの中のどこにでもなり得るので、
    /// **文脈に依らず必ず通る形**でなければならない。静的メソッドならそうなる。
    /// 名前を <c>global::</c> 付きで書くので、スクリプト側で同名の型を
    /// 作られても取り違えない。
    /// (8c までは「スクリプトの中に <c>class</c> を書かれると globals の
    /// <c>crk</c> が見えない」という理由も挙げていたが、
    /// 8c-3 で <c>crk</c> が静的プロパティになったのでそれは無くなった。
    /// それでも <c>crk</c> は実行中しか使えないので、ここは静的のままでよい。)</para>
    ///
    /// <para><b>速さ。</b>ループ 1 周ごとに呼ばれるので、何もしていないときは
    /// 静的フィールドを 1 つ読むだけで返す。<see cref="AsyncLocal{T}"/> を引くのは
    /// 「今どれかのスクリプトに打ち切りを頼んでいる」間だけ。</para>
    /// </summary>
    public static class ScriptGuard
    {
        /// <summary>
        /// 今走っているスクリプトの打ち切りの合図。
        ///
        /// <see cref="AsyncLocal{T}"/> なので <c>await</c> をまたいでも、
        /// スクリプトが自分で <c>Task.Run</c> しても付いていく
        /// ([ThreadStatic] だとどちらも落とす)。
        /// </summary>
        static readonly AsyncLocal<CancellationToken> Current = new AsyncLocal<CancellationToken>();

        /// <summary>打ち切りを頼んでいて、まだ終わっていないスクリプトの数。</summary>
        static int pending;

        /// <summary>
        /// ループの頭から呼ばれる。打ち切りを頼まれていたら例外で抜ける。
        ///
        /// <b>誰も打ち切られていない間は静的フィールドを 1 つ読むだけ。</b>
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Tick()
        {
            if (Volatile.Read(ref pending) == 0) return;
            Current.Value.ThrowIfCancellationRequested();
        }

        /// <summary>スクリプトを走らせる直前に、その打ち切りの合図を置く。</summary>
        internal static void Enter(CancellationToken ct) => Current.Value = ct;

        /// <summary>打ち切りを頼んだ。ここから <see cref="Tick"/> が本気で見に行く。</summary>
        internal static void BeginCancel() => Interlocked.Increment(ref pending);

        /// <summary>
        /// 打ち切りを頼んだスクリプトが実際に終わった。
        ///
        /// 終わらないスクリプト (<c>goto</c> で組んだ無限ループなど) が残ると
        /// ここまで来ないが、そのときの損は <see cref="Tick"/> が
        /// <see cref="AsyncLocal{T}"/> を引き続けることだけで、動きは変わらない。
        /// </summary>
        internal static void EndCancel() => Interlocked.Decrement(ref pending);
    }
}
