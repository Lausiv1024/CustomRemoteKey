using ModernWpf.Controls;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CustomRemoteKey.Behaviours.Views
{
    /// <summary>
    /// スクリプトの設定UI (Phase 8)。
    ///
    /// **コードエディタ (AvalonEdit など) は入れない。** 素の複数行テキストボックス
    /// にしておけば、Phase 9 の Avalonia 移行はこのファイルを書き直すだけで済む。
    /// 色分けや補完が欲しくなったら、外部ファイル参照を足して好きなエディタに
    /// 任せる方が安い (Goal.md「Phase 8 の仕様」)。
    ///
    /// 「試しに実行」は必須。**コンパイルエラーをその場に出す。**
    /// 保存してスマホを取って押しに行って初めて気づくのでは遅い。
    /// </summary>
    public sealed class ScriptBehaviourView : IBehaviourView
    {
        readonly ScriptBehaviour behaviour;

        readonly TextBox source = new TextBox
        {
            AcceptsReturn = true,
            AcceptsTab = true,
            MinHeight = 220,
            MaxHeight = 360,
            FontFamily = new FontFamily("Consolas, Courier New, monospace"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            TextWrapping = TextWrapping.NoWrap,
        };

        readonly TextBox timeout = new TextBox { Width = 90, HorizontalAlignment = HorizontalAlignment.Left };
        readonly Button checkButton = new Button();
        readonly Button testButton = new Button();

        readonly TextBlock output = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Consolas, Courier New, monospace"),
        };

        public ScriptBehaviourView(ScriptBehaviour behaviour)
        {
            this.behaviour = behaviour;

            source.Text = behaviour.Source ?? "";
            source.TextChanged += (s, e) =>
            {
                behaviour.Source = source.Text;
                MainWindow.Instance?.MarkConfigDirty();
            };

            // 打ち終わった時点で組んでおく。押した瞬間にコンパイルさせないため、
            // そしてエラーに早く気づかせるため。
            source.LostFocus += async (s, e) => await CheckAsync();

            timeout.Text = behaviour.TimeoutMs.ToString();
            timeout.TextChanged += (s, e) =>
            {
                if (!int.TryParse(timeout.Text, out int value)) return;
                if (value <= 0) return;

                behaviour.TimeoutMs = value;
                MainWindow.Instance?.MarkConfigDirty();
            };

            checkButton.Content = "構文を確かめる";
            checkButton.Click += async (s, e) => await CheckAsync();

            testButton.Content = "試しに実行";
            testButton.Click += async (s, e) => await TestAsync();
        }

        public void Build(SimpleStackPanel parent)
        {
            parent.Children.Add(new TextBlock
            {
                Text = "C# スクリプト。crk.Key / crk.Text / crk.Sleep / crk.Launch /"
                     + " crk.Sound / crk.Profile / crk.Volume / crk.Http / crk.Store / crk.Log が使える。",
                TextWrapping = TextWrapping.Wrap,
            });
            parent.Children.Add(new TextBlock
            {
                Text = "void OnPress() / void OnRelease() を書けば押下と離しを分けられる。"
                     + " 書かなければ本文全体が押下時の処理になる。",
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.7,
            });
            parent.Children.Add(source);

            parent.Children.Add(new TextBlock { Text = "打ち切りまでの時間 (ミリ秒)" });
            parent.Children.Add(timeout);

            var buttons = new SimpleStackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
            };
            buttons.Children.Add(checkButton);
            buttons.Children.Add(testButton);
            parent.Children.Add(buttons);

            parent.Children.Add(output);
        }

        /// <summary>組み直してエラーだけ見る。走らせない。</summary>
        async System.Threading.Tasks.Task CheckAsync()
        {
            output.Text = "確認中...";
            var compiled = await behaviour.RecompileAsync();

            if (!compiled.Ok)
            {
                output.Text = compiled.Errors;
                return;
            }

            output.Text = compiled.HasEntryPoints
                ? "OK (OnPress / OnRelease を使う)"
                : "OK";
        }

        /// <summary>
        /// 走らせる。**UI スレッドを止めない**ので、押した後もウィンドウは動く。
        /// </summary>
        async System.Threading.Tasks.Task TestAsync()
        {
            output.Text = "実行中...";
            testButton.IsEnabled = false;
            try
            {
                // 編集中のデバイスと面を渡す。crk.Profile() の宛先になる。
                output.Text = await behaviour.TestRunAsync(MainWindow.Instance?.EditingContext());
            }
            catch (Exception ex)
            {
                output.Text = ex.Message;
            }
            finally
            {
                testButton.IsEnabled = true;
            }
        }
    }
}
