using System;
using System.Threading;

namespace CustomRemoteKey.Scripting
{
    /// <summary>
    /// スクリプトから <c>crk</c> という名前を見せるところ (Phase 8c-3)。
    ///
    /// <para><b>なぜ globals をやめたのか。</b>Phase 8 では
    /// <c>ScriptGlobals</c> というクラスの <c>crk</c> フィールドを
    /// Roslyn に渡していた。走らせる方はそれで足りるが、
    /// <b>エディタには globals を教える口が無い</b>ので、
    /// 8c-2 でエディタを入れた途端に <c>crk</c> にだけ
    /// 「存在しません」と波線が出るようになった (Goal.md「エディタの検証」)。</para>
    ///
    /// <para><b>代わりに <c>using static</c> で見せる。</b>
    /// この型を <see cref="ScriptHost.Imports"/> に完全名で入れると、
    /// Roslyn が <c>using static</c> として扱い、静的プロパティの
    /// <see cref="crk"/> が裸の名前で見えるようになる。
    /// <b>Imports はエディタと走らせる方で共用している</b>ので、
    /// 1 か所足すだけで両方に効く。<b>スクリプトの書き方は変わらない</b>
    /// (今までどおり <c>crk.Log(...)</c> と書ける)。</para>
    ///
    /// <para><b>おまけで 1 つ制限が消えた。</b>globals だった頃は
    /// スクリプトの中に <c>class</c> や <c>static</c> ローカル関数を書くと、
    /// その中から <c>crk</c> が見えなかった (CS0120: 静的でないメンバ)。
    /// 静的プロパティになったので、そこからも呼べる。</para>
    ///
    /// <para><b>public な静的メンバをここに増やさないこと。</b>
    /// <c>using static</c> は静的メンバを丸ごと撒くので、足したぶんだけ
    /// スクリプトのトップレベルの補完が汚れる。</para>
    /// </summary>
    public static class ScriptApi
    {
        /// <summary>
        /// <see cref="AsyncLocal{T}"/> なので <c>await</c> をまたいでも、
        /// スクリプトが自分で <c>Task.Run</c> しても付いていく
        /// ([ThreadStatic] だとどちらも落とす)。<see cref="ScriptGuard"/> と同じ理由。
        ///
        /// スクリプトを同時に走らせても混ざらない。それぞれが別の
        /// <c>Task.Run</c> から始まるので、流れごとに別の値を持つ。
        /// </summary>
        static readonly AsyncLocal<Crk> Current = new AsyncLocal<Crk>();

        /// <summary>
        /// スクリプトの中の <c>crk</c> がこれ。
        ///
        /// **名前を大文字にしないこと。** この名前がそのまま
        /// スクリプトに見える名前になる。
        /// </summary>
        public static Crk crk
        {
            get
            {
                var value = Current.Value;
                if (value == null)
                {
                    // null を返して NullReferenceException にすると、
                    // スクリプトを書いた人には何が起きたか分からない。
                    throw new InvalidOperationException(
                        "crk はスクリプトの実行中しか使えません"
                        + " (ScriptHost.RunAsync の外から呼ばれました)。");
                }
                return value;
            }
        }

        /// <summary>
        /// 走らせる直前に本体が入れる。**internal なのは意図的。**
        /// public にするとスクリプトから <c>Enter(...)</c> が見えてしまう。
        /// </summary>
        internal static void Enter(Crk value) => Current.Value = value;
    }
}
