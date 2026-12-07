using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Linq;

namespace CustomRemoteKey.Scripting
{
    /// <summary>
    /// ループの本体の頭に打ち切りの確認を差し込む (Phase 8c)。
    ///
    /// <para><b>これが無いと止められないスクリプトがある。</b>
    /// .NET Core に <c>Thread.Abort</c> は無いので、走っているスレッドを
    /// 外から殺す手は無い。<c>crk</c> のメソッドは頭で打ち切りを見るが、
    /// <c>while(true){n++;}</c> のように <c>crk</c> を一度も呼ばないループには
    /// 見る機会がそもそも来ない。だから**呼ぶ機会の方を差し込む**。</para>
    ///
    /// <para><b>行番号をずらさない。</b>差し込む文には改行を付けない
    /// (<c>{</c> と同じ行に入る) ので、書き換えても行番号は変わらない。
    /// それでも<b>エラーの診断は元のソースから採る</b>ことにしてある。
    /// 万一ずれても、ユーザーが見ている文字列と食い違わせないため。</para>
    ///
    /// <para><b>抜け。</b><c>goto</c> で組んだ無限ループと、
    /// ループを使わない無限再帰は止められない
    /// (後者はどのみちスタックが尽きて例外になる)。</para>
    /// </summary>
    public static class LoopGuard
    {
        /// <summary>
        /// 差し込む文。<c>global::</c> を付けてあるので、スクリプト側で
        /// <c>ScriptGuard</c> という名前の型を作られても取り違えない。
        ///
        /// **改行を持たせない。** 持たせると以降の行番号がずれる。
        /// </summary>
        static readonly StatementSyntax Check =
            SyntaxFactory.ParseStatement("global::CustomRemoteKey.Scripting.ScriptGuard.Tick();");

        // スクリプトとして解釈する (トップレベルに文を書けるようにする)。
        static readonly CSharpParseOptions ParseOptions =
            CSharpParseOptions.Default.WithKind(SourceCodeKind.Script);

        /// <summary>
        /// 書き換えたソースを返す。ループが 1 つも無ければ <paramref name="source"/> を
        /// そのまま返す (呼ぶ側はこれを見て、2 度目のコンパイルを省く)。
        /// </summary>
        public static string Inject(string source)
        {
            if (string.IsNullOrWhiteSpace(source)) return source;

            var tree = CSharpSyntaxTree.ParseText(source, ParseOptions);

            // ここで構文エラーが出るのは、呼ぶ側が既に本物のコンパイルを
            // 通した後だからおかしい (解析の設定の食い違いなど)。
            // **その場合は書き換えない。** 動くものを壊す方が高くつく。
            if (tree.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error))
                return source;

            var root = tree.GetRoot();
            var rewritten = new Rewriter().Visit(root);

            return ReferenceEquals(rewritten, root) ? source : rewritten.ToFullString();
        }

        sealed class Rewriter : CSharpSyntaxRewriter
        {
            public override SyntaxNode VisitWhileStatement(WhileStatementSyntax node)
            {
                var visited = (WhileStatementSyntax)base.VisitWhileStatement(node);
                return visited.WithStatement(Guard(visited.Statement));
            }

            public override SyntaxNode VisitForStatement(ForStatementSyntax node)
            {
                var visited = (ForStatementSyntax)base.VisitForStatement(node);
                return visited.WithStatement(Guard(visited.Statement));
            }

            public override SyntaxNode VisitDoStatement(DoStatementSyntax node)
            {
                var visited = (DoStatementSyntax)base.VisitDoStatement(node);
                return visited.WithStatement(Guard(visited.Statement));
            }

            public override SyntaxNode VisitForEachStatement(ForEachStatementSyntax node)
            {
                var visited = (ForEachStatementSyntax)base.VisitForEachStatement(node);
                return visited.WithStatement(Guard(visited.Statement));
            }

            /// <summary>分解つきの <c>foreach (var (a, b) in ...)</c>。別の型になる。</summary>
            public override SyntaxNode VisitForEachVariableStatement(ForEachVariableStatementSyntax node)
            {
                var visited = (ForEachVariableStatementSyntax)base.VisitForEachVariableStatement(node);
                return visited.WithStatement(Guard(visited.Statement));
            }

            /// <summary>
            /// 本体の頭に確認を入れる。
            /// <c>while (x) n++;</c> のように <c>{}</c> が無い書き方は、
            /// **ブロックで包む** (包まないと本体が確認だけに置き換わってしまう)。
            /// </summary>
            static StatementSyntax Guard(StatementSyntax body)
            {
                if (body is BlockSyntax block)
                    return block.WithStatements(block.Statements.Insert(0, Check));

                return SyntaxFactory.Block(Check, body);
            }
        }
    }
}
