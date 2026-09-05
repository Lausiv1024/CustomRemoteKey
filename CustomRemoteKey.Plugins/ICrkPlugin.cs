using System;

namespace CustomRemoteKey.Plugins
{
    /// <summary>
    /// API の版 (Phase 10)。
    ///
    /// **プラグインは <c>plugin.json</c> でこの数を名乗る。**
    /// 合わなければ本体は読み込まずに理由を出す。
    /// 黙って読み込んで後から <c>MissingMethodException</c> で落ちるより、
    /// 入口で断る方がずっと分かりやすい
    /// (Info のプロトコル版で同じ考え方を既に入れてある)。
    ///
    /// <b>既存のプラグインが壊れる変え方をしたら必ず上げること</b>
    /// (インターフェースにメソッドを足す、引数を変える、型を消す)。
    /// **型を足すだけの追加では上げない。** 照合は完全一致なので、
    /// 上げれば今あるプラグインが全部読み込めなくなる。
    /// 壊れないのに全部作り直させるのは高すぎる。
    /// </summary>
    public static class PluginApi
    {
        /// <summary>今の版。<c>plugin.json</c> の <c>ApiVersion</c> に同じ数を書く。</summary>
        public const int Version = 1;
    }

    /// <summary>
    /// プラグインの入口 (Phase 10)。
    ///
    /// <para>プラグインの dll に**この型を実装したクラスを 1 つ**置き、
    /// <c>plugin.json</c> の <c>EntryType</c> に完全名を書く
    /// (書かなければ本体が探す)。</para>
    ///
    /// <para><b>UI の型は出てこない。</b>ここに UI が入ると、
    /// 本体の UI を入れ替えるだけでプラグインが全部壊れる。
    /// 設定画面は本体がスキーマを見て描く (Phase 10c)。</para>
    ///
    /// <para><b>プラグインは本体と同じプロセスで動く。サンドボックスは無い。</b>
    /// 別の <c>AssemblyLoadContext</c> に載せてはいるが、それで得られるのは
    /// 「依存ライブラリの版を分けられる」ことだけで、
    /// 落ちたときに本体を守ってはくれない
    /// (Goal.md「Phase 10 の仕様」に実測を書いてある)。</para>
    /// </summary>
    public interface ICrkPlugin
    {
        /// <summary>
        /// 人が読む名前。設定画面とログに出る。
        /// <c>plugin.json</c> の <c>Name</c> とは別で、こちらは表示用。
        /// </summary>
        string DisplayName { get; }

        /// <summary>
        /// 読み込まれた直後に 1 度だけ呼ばれる。
        ///
        /// **ここで重い処理をしないこと。** アプリの起動が丸ごと遅くなる。
        /// 接続などは最初に使われたときに行う。
        ///
        /// 例外を投げたら、そのプラグインだけ読み込まれなかった扱いになる
        /// (本体は動き続ける)。
        /// </summary>
        void Initialize(IPluginHost host);

        /// <summary>
        /// アプリを閉じるときに呼ばれる。
        /// **呼ばれないことがある**ので、これに頼って何かを保存しない
        /// (強制終了されたら通らない)。
        /// </summary>
        void Shutdown();
    }

    /// <summary>
    /// プラグインから本体に頼めること (Phase 10)。
    ///
    /// **本体の型をここから漏らさない。** ここが太るほど、
    /// 本体を変えたときにプラグインが壊れやすくなる。
    /// </summary>
    public interface IPluginHost
    {
        /// <summary>
        /// スクリプトに見せる API を登録する。
        /// スクリプト側は <c>crk.Use&lt;T&gt;()</c> で受け取る (Phase 10b)。
        ///
        /// <para><b><typeparamref name="TService"/> に出す型は、
        /// BCL とこの契約アセンブリと自分自身の型だけにすること。</b>
        /// 依存ライブラリの型を引数や戻り値に出すと、その型だけが
        /// 別々に解決されてキャストで落ちる
        /// (Goal.md「Phase 10 の仕様」の ALC の項)。</para>
        /// </summary>
        void Provide<TService>(TService service) where TService : class;

        /// <summary>
        /// ログに出す。**本体の標準出力に出る。**
        /// プラグイン名が頭に付くので、自分で付けなくてよい。
        /// </summary>
        void Log(string message);

        /// <summary>
        /// このプラグインが自由に使ってよいフォルダ。
        /// 呼んだ時点で作られている。**他のプラグインとは別の場所**。
        /// </summary>
        string DataDirectory { get; }
    }
}
