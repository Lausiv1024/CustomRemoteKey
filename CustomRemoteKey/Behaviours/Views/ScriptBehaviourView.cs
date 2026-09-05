using Microsoft.Win32;
using ModernWpf.Controls;
using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CustomRemoteKey.Behaviours.Views
{
    /// <summary>
    /// スクリプトの設定UI (Phase 8)。
    ///
    /// **コードエディタはまだ入れていない。** 素の複数行テキストボックスなので、
    /// 補完も色分けも無い。本格的に書くなら「ファイルにする」で外に出して
    /// VS Code などで書く方が早い (Goal.md「エディタの内蔵 (Phase 8c-2 で検討)」)。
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
            MinHeight = 200,
            MaxHeight = 340,
            FontFamily = new FontFamily("Consolas, Courier New, monospace"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            TextWrapping = TextWrapping.NoWrap,
        };

        readonly TextBlock sourceHint = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.7 };

        readonly TextBox path = new TextBox();
        readonly Button browseButton = new Button();
        readonly Button exportButton = new Button();
        readonly Button openButton = new Button();
        readonly Button inlineButton = new Button();

        readonly TextBox timeout = new TextBox { Width = 90, HorizontalAlignment = HorizontalAlignment.Left };
        readonly Button checkButton = new Button();
        readonly Button testButton = new Button();

        readonly TextBlock output = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Consolas, Courier New, monospace"),
        };

        /// <summary>
        /// 外部ファイルを読んでいる間は、テキストボックスの編集を本体へ書き戻さない。
        /// **中身を表示に流し込むとき TextChanged が走る**ので、その巻き添えも防ぐ。
        /// </summary>
        bool suppressWrite;

        public ScriptBehaviourView(ScriptBehaviour behaviour)
        {
            this.behaviour = behaviour;

            source.TextChanged += (s, e) =>
            {
                if (suppressWrite) return;
                behaviour.Source = source.Text;
                MainWindow.Instance?.MarkConfigDirty();
            };

            // 打ち終わった時点で組んでおく。押した瞬間にコンパイルさせないため、
            // そしてエラーに早く気づかせるため。
            source.LostFocus += async (s, e) => await CheckAsync();

            path.Text = behaviour.ScriptPath ?? "";
            path.TextChanged += (s, e) =>
            {
                behaviour.ScriptPath = path.Text;
                MainWindow.Instance?.MarkConfigDirty();
                UpdateMode();
            };

            browseButton.Content = "ファイルを選ぶ...";
            browseButton.Click += (s, e) => Browse();

            exportButton.Content = "ファイルに書き出す...";
            exportButton.Click += (s, e) => Export();

            openButton.Content = "エディタで開く";
            openButton.Click += (s, e) => OpenInEditor();

            inlineButton.Content = "設定の中に戻す";
            inlineButton.Click += (s, e) => BackToInline();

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

            // ファイルが外で保存されたら、表示も合わせる。
            behaviour.Reloaded += OnReloaded;
            source.Unloaded += (s, e) => behaviour.Reloaded -= OnReloaded;

            UpdateMode();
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
            parent.Children.Add(sourceHint);
            parent.Children.Add(source);

            parent.Children.Add(new TextBlock
            {
                Text = "読み込むファイル (空なら上の内容を使う。相対パスは設定ファイルと同じ場所から)",
                TextWrapping = TextWrapping.Wrap,
            });
            parent.Children.Add(path);

            var fileButtons = new SimpleStackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            fileButtons.Children.Add(browseButton);
            fileButtons.Children.Add(exportButton);
            fileButtons.Children.Add(openButton);
            fileButtons.Children.Add(inlineButton);
            parent.Children.Add(fileButtons);

            parent.Children.Add(new TextBlock { Text = "打ち切りまでの時間 (ミリ秒)" });
            parent.Children.Add(timeout);

            var buttons = new SimpleStackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            buttons.Children.Add(checkButton);
            buttons.Children.Add(testButton);
            parent.Children.Add(buttons);

            parent.Children.Add(output);
        }

        // ------------------------------------------------------------------
        // 設定の中 / 外部ファイル の切り替え
        // ------------------------------------------------------------------

        /// <summary>
        /// どちらのモードかで見た目を変える。
        /// **外部ファイルのときは編集させない。** ここで打てるようにすると、
        /// ファイル側と設定側のどちらが本物か分からなくなる。
        /// </summary>
        void UpdateMode()
        {
            bool usingFile = !string.IsNullOrEmpty(behaviour.ScriptPath);

            source.IsReadOnly = usingFile;
            openButton.IsEnabled = usingFile;
            inlineButton.IsEnabled = usingFile;
            exportButton.IsEnabled = !usingFile;

            ShowSource();

            sourceHint.Text = usingFile
                ? "外部ファイルを読んでいます (ここでは編集できません)。"
                  + " エディタで保存すると自動で組み直します。"
                : "設定ファイルの中に持っています。";
        }

        /// <summary>今のソースを表示に流し込む。読めなければ理由を出す。</summary>
        void ShowSource()
        {
            string error;
            string text = behaviour.ReadSource(out error);

            suppressWrite = true;
            try { source.Text = text ?? ""; }
            finally { suppressWrite = false; }

            if (error != null) output.Text = error;
        }

        void OnReloaded()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;

            dispatcher.BeginInvoke(new Action(() =>
            {
                ShowSource();
                output.Text = "ファイルが変わったので読み直しました。";
            }));
        }

        void Browse()
        {
            var dialog = new OpenFileDialog
            {
                Title = "スクリプトのファイルを選択",
                Filter = "C# スクリプト (*.csx;*.cs)|*.csx;*.cs|すべてのファイル (*.*)|*.*",
                InitialDirectory = Model.ConfigStore.DirectoryPath,
            };
            if (dialog.ShowDialog() != true) return;

            // TextChanged が behaviour への反映と UpdateMode まで面倒を見る。
            path.Text = dialog.FileName;
        }

        /// <summary>
        /// 今の中身をファイルに書き出して、そのファイルを読む形に切り替える。
        /// **設定の中で書き始めて、育ったら外に出す**のが自然な流れなので、
        /// その一歩を 1 ボタンにしてある。
        /// </summary>
        void Export()
        {
            var dialog = new SaveFileDialog
            {
                Title = "スクリプトの書き出し先",
                Filter = "C# スクリプト (*.csx)|*.csx|すべてのファイル (*.*)|*.*",
                DefaultExt = ".csx",
                InitialDirectory = Model.ConfigStore.DirectoryPath,
                FileName = "script.csx",
            };
            if (dialog.ShowDialog() != true) return;

            try
            {
                File.WriteAllText(dialog.FileName, behaviour.Source ?? "");
            }
            catch (Exception ex)
            {
                output.Text = "書き出せませんでした: " + ex.Message;
                return;
            }

            path.Text = dialog.FileName;
            output.Text = "書き出しました: " + dialog.FileName;
        }

        /// <summary>既定のエディタで開く。Phase 7 の LaunchBehaviour と同じ経路。</summary>
        void OpenInEditor()
        {
            string target = behaviour.ResolvedPath;
            if (target == null) return;

            bool opened = new LaunchBehaviour { Target = target }.Launch();
            output.Text = opened ? "エディタで開きました。" : "開けませんでした。";
        }

        /// <summary>
        /// ファイルの中身を設定の中に取り込み、参照をやめる。
        /// **中身を先に取り込む。** 参照だけ外すと、書いたものが消えたように見える。
        /// </summary>
        void BackToInline()
        {
            string error;
            string text = behaviour.ReadSource(out error);

            if (error != null)
            {
                output.Text = error + Environment.NewLine + "取り込めないので参照はそのままにします。";
                return;
            }

            behaviour.Source = text ?? "";
            path.Text = "";
            output.Text = "設定の中に取り込みました。";
        }

        // ------------------------------------------------------------------
        // 確認 / 試し実行
        // ------------------------------------------------------------------

        /// <summary>組み直してエラーだけ見る。走らせない。</summary>
        async Task CheckAsync()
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
        async Task TestAsync()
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
