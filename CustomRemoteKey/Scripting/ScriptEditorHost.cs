using Avalonia.Styling;
using RoslynPad.Editor;
using RoslynPad.Roslyn;
using RoslynPad.Themes;
using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;

namespace CustomRemoteKey.Scripting
{
    /// <summary>
    /// コードエディタの土台 (Phase 8c-2)。補完・色分け・波線を出す
    /// <c>RoslynHost</c> と配色をここで用意する。
    ///
    /// <para><b>実行時とは別の Roslyn を立てている。</b>
    /// <see cref="ScriptHost"/> は「押されたら走らせる」ためのもので、
    /// こちらは「打っている間の見え方」のためのもの。同じにはできないが、
    /// <b>参照と using だけは必ず同じものを渡す</b>
    /// (<see cref="ScriptHost.ReferencedAssemblies"/> /
    /// <see cref="ScriptHost.Imports"/>)。ずれると
    /// 「補完に出るのに走らせるとエラー」になる。</para>
    ///
    /// <para><b>重い。</b>立ち上げに 0.5 秒ほどかかるので、
    /// アプリの起動時ではなく**エディタを最初に開いたとき**に、
    /// スレッドプールで作る。1 度作れば以降は使い回す。</para>
    /// </summary>
    public static class ScriptEditorHost
    {
        static readonly object gate = new object();
        static Task<RoslynHost> creating;

        /// <summary>
        /// 土台を返す。まだなら作る。**同時に呼ばれても 1 つしか作らない。**
        /// </summary>
        public static Task<RoslynHost> GetAsync()
        {
            lock (gate)
            {
                if (creating == null) creating = Task.Run(() => Create());
                return creating;
            }
        }

        static RoslynHost Create()
        {
            return new RoslynHost(
                additionalAssemblies: new[]
                {
                    Assembly.Load("RoslynPad.Roslyn.Avalonia"),
                    Assembly.Load("RoslynPad.Editor.Avalonia"),
                },
                references: RoslynHostReferences.NamespaceDefault.With(
                    assemblyReferences: ScriptHost.ReferencedAssemblies,
                    imports: ScriptHost.Imports));
        }

        // ------------------------------------------------------------------
        // 配色
        // ------------------------------------------------------------------

        /// <summary>
        /// VS Code の配色。**明暗の 2 つを OS のテーマに合わせて使い分ける。**
        ///
        /// 素の <see cref="ClassificationHighlightColors"/> は明るいテーマ前提で、
        /// 既定の文字色が黒。暗いテーマで使うと**修飾の付かない識別子が
        /// 背景に溶けて消える** (キーワードと型名だけ浮いて見える)。
        ///
        /// 8b で「外部ファイルは VS Code で書く」形にしたので、
        /// 行き来したときに違和感が無いよう VS Code の既定と同じものを選んだ。
        /// </summary>
        static IClassificationHighlightColors darkColors;
        static IClassificationHighlightColors lightColors;

        public static async Task<IClassificationHighlightColors> ColorsAsync(ThemeVariant variant)
        {
            bool dark = variant == ThemeVariant.Dark;

            var cached = dark ? darkColors : lightColors;
            if (cached != null) return cached;

            IClassificationHighlightColors colors;
            try
            {
                var theme = await ReadThemeAsync(dark).ConfigureAwait(false);
                colors = new ThemeClassificationColors(theme);
            }
            catch (Exception ex)
            {
                // 配色が読めなくてもエディタは使える。既定に落として先へ進む。
                Console.WriteLine("エディタの配色を読めませんでした: {0}", ex.Message);
                colors = new ClassificationHighlightColors();
            }

            if (dark) darkColors = colors; else lightColors = colors;
            return colors;
        }

        static async Task<Theme> ReadThemeAsync(bool dark)
        {
            string folder = EnsureThemeFiles();
            string file = Path.Combine(folder, dark ? "dark_modern.json" : "light_modern.json");

            return await new VsCodeThemeReader()
                .ReadThemeAsync(file, dark ? ThemeType.Dark : ThemeType.Light)
                .ConfigureAwait(false);
        }

        /// <summary>
        /// テーマの JSON を取り出して置く場所を返す。
        ///
        /// <para><b>なぜファイルに出すのか。</b>テーマは
        /// <c>RoslynPad.Themes</c> に埋め込まれているが、公開されている読み口は
        /// <b>ファイルのパスしか受け取らない</b> (埋め込みから直に読む方は
        /// 公開されていない)。しかも VS Code のテーマは他のテーマを
        /// <c>include</c> していて、その解決先は<b>隣のファイル</b>。
        /// dark_modern → dark_plus → dark_vs と辿るので、
        /// **1 つだけ出しても読めない。まとめて出す。**</para>
        /// </summary>
        static string EnsureThemeFiles()
        {
            string folder = Path.Combine(Path.GetTempPath(), "CustomRemoteKey", "themes");
            Directory.CreateDirectory(folder);

            var source = typeof(Theme).Assembly;
            const string prefix = "RoslynPad.Themes.Themes.";

            foreach (string name in source.GetManifestResourceNames())
            {
                if (!name.StartsWith(prefix, StringComparison.Ordinal)) continue;

                string target = Path.Combine(folder, name.Substring(prefix.Length));
                if (File.Exists(target)) continue;

                using (var input = source.GetManifestResourceStream(name))
                using (var output = File.Create(target))
                    input.CopyTo(output);
            }

            return folder;
        }
    }
}
