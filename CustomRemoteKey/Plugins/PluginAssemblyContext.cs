using System;
using System.Reflection;
using System.Runtime.Loader;

namespace CustomRemoteKey.Plugins
{
    /// <summary>
    /// プラグイン 1 つぶんの読み込み先 (Phase 10a)。
    ///
    /// <para><b>なぜ本体と分けるのか。</b>プラグインごとに依存ライブラリの版を
    /// 分けられるようにするため。既定の <c>AssemblyLoadContext</c> にまとめて
    /// 載せると、同じ名前のライブラリは**先に読まれた方が勝つ**ので、
    /// 2 つのプラグインが別々の版を抱えていると後の方が壊れる。</para>
    ///
    /// <para><b>分けるだけでは足りない (実測)。</b>スクリプトからプラグインの
    /// API を呼ぶと、Roslyn はアセンブリを**名前で**解決するので、
    /// 既定の <c>AssemblyLoadContext</c> に同じ dll がもう 1 枚読み込まれる。
    /// 本体が触っている実体と別物になり、しかも**例外は出ない**。
    /// 本体の設定画面で繋いだ先と、スクリプトが触る先が食い違う
    /// (Goal.md「Phase 10 の仕様」に測った表がある)。
    /// そこで <see cref="Bridge"/> で既定の側に実体を渡す。</para>
    ///
    /// <para><b>取り外せるようにはならない。</b>橋を架けた時点で既定の側から
    /// 届くので、<c>isCollectible</c> にしても実際には外れない。
    /// 入れ替えるにはアプリの再起動が要る。嘘にならないよう
    /// <c>isCollectible</c> は立てていない。</para>
    /// </summary>
    sealed class PluginAssemblyContext : AssemblyLoadContext
    {
        readonly AssemblyDependencyResolver resolver;

        public PluginAssemblyContext(string assemblyPath, string name)
            : base(name) => resolver = new AssemblyDependencyResolver(assemblyPath);

        protected override Assembly Load(AssemblyName name)
        {
            // **契約だけは必ず既定の側に返す。**
            // ここで自前に読むと、本体の ICrkPlugin とプラグインの ICrkPlugin が
            // 別の型になり、キャストが通らなくなる (プラグイン読み込みの定石)。
            if (name.Name == ContractAssemblyName) return null;

            string found = resolver.ResolveAssemblyToPath(name);
            return found == null ? null : LoadFromAssemblyPath(found);
        }

        internal const string ContractAssemblyName = "CustomRemoteKey.Plugins";

        /// <summary>
        /// 既定の側が同じ名前を探しに来たら、こちらの実体を渡す。
        /// **これが無いとスクリプトが複製を掴む** (上の説明を参照)。
        /// </summary>
        public static void Bridge(Assembly plugin)
        {
            string name = plugin.GetName().Name;
            Default.Resolving += (context, wanted) =>
                wanted.Name == name ? plugin : null;
        }
    }
}
