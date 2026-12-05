using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CustomRemoteKey.Scripting;
using CustomRemoteKey.Ui;
using Microsoft.CodeAnalysis;
using RoslynPad.Editor;
using RoslynPad.Roslyn;
using System;
using System.IO;
using System.Threading.Tasks;

namespace CustomRemoteKey.Behaviours.Views
{
    /// <summary>
    /// スクリプトの設定UI (Phase 8、8c-2 でエディタを内蔵)。
    ///
    /// <para>本文の入力は <see cref="RoslynCodeEditor"/>。補完・色分け・波線が出る。
    /// 土台の用意に 0.5 秒ほどかかるので**エディタを最初に開いたときに**作り、
    /// それまでは素のテキストエディタとして打てる (待たせない)。</para>
    ///
    /// <para><c>crk</c> も含めて波線は出ない (Phase 8c-3)。
    /// 見せ方は <see cref="ScriptApi"/> を参照。</para>
    ///
    /// 「試しに実行」は必須。**コンパイルエラーをその場に出す。**
    /// 保存してスマホを取って押しに行って初めて気づくのでは遅い。
    /// </summary>
    public sealed class ScriptBehaviourView : IBehaviourView
    {
        readonly ScriptBehaviour behaviour;

        readonly RoslynCodeEditor source = new RoslynCodeEditor
        {
            MinHeight = 200,
            MaxHeight = 340,
            // Avalonia の FontFamily は Parse で代替候補を並べられる。
            FontFamily = FontFamily.Parse("Consolas, Courier New"),
            FontSize = 14,
            ShowLineNumbers = true,
            IsBraceCompletionEnabled = true,
        };

        /// <summary>
        /// エディタが持っている文書。**設定画面を閉じるときに手放す。**
        /// ボタンを選び直すたびにこの View は作り直されるので、
        /// 放っておくと Roslyn のワークスペースに文書が溜まる。
        /// </summary>
        DocumentId documentId;
        IRoslynHost documentHost;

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
            FontFamily = FontFamily.Parse("Consolas, Courier New"),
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

            source.ContextMenu = BuildContextMenu();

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
            browseButton.Click += (s, e) => _ = Browse();

            exportButton.Content = "ファイルに書き出す...";
            exportButton.Click += (s, e) => _ = Export();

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
            source.Unloaded += (s, e) =>
            {
                behaviour.Reloaded -= OnReloaded;
                CloseDocument();
            };

            UpdateMode();
        }

        // ------------------------------------------------------------------
        // エディタの土台 (Phase 8c-2)
        // ------------------------------------------------------------------

        /// <summary>
        /// 補完と色分けを繋ぐ。**待たせない。**
        /// 土台ができるまでの間も素のテキストエディタとして打てる。
        /// </summary>
        async Task SetUpEditorAsync()
        {
            try
            {
                var host = await ScriptEditorHost.GetAsync();
                var colors = await ScriptEditorHost.ColorsAsync(
                    Avalonia.Application.Current.ActualThemeVariant);

                // 待っている間に別のボタンへ移られていたら、もう繋がない。
                if (source.Parent == null || documentId != null) return;

                // **本文は空で始める。** InitializeAsync に文字列を渡すと
                // 今ある中身に**追記**される (置き換えではない)。既に流し込んだ
                // 後に渡すと同じ内容が 2 つ並ぶ (実機で踏んだ)。
                // 中身を入れるのは ShowSource の役目に一本化する。
                documentId = await source.InitializeAsync(host, colors,
                    Model.ConfigStore.DirectoryPath, "", SourceCodeKind.Script);
                documentHost = host;

                ShowSource();
            }
            catch (Exception ex)
            {
                // 補完が無くても打てる。エディタごと使えなくする理由はない。
                Console.WriteLine("エディタの補完を用意できませんでした: {0}", ex.Message);
            }
        }

        /// <summary>
        /// 右クリックのメニュー。**RoslynPad が付けるものは差し替える。**
        ///
        /// <para>RoslynPad は <c>Command</c> だけ指定した <see cref="MenuItem"/> を
        /// 3 つ (切り取り / コピー / 貼り付け) 付けてくる。WPF ならコマンド名が
        /// 見出しになるが、Avalonia はそうしないので<b>文字の無い箱が 3 つ並ぶ</b>
        /// (実機で踏んだ)。見出しを自前で持ったものに置き換える。</para>
        /// </summary>
        ContextMenu BuildContextMenu()
        {
            var undo = MenuItemFor("元に戻す", "Ctrl+Z", () => source.Undo());
            var redo = MenuItemFor("やり直し", "Ctrl+Y", () => source.Redo());
            var cut = MenuItemFor("切り取り", "Ctrl+X", () => source.Cut());
            var copy = MenuItemFor("コピー", "Ctrl+C", () => source.Copy());
            var paste = MenuItemFor("貼り付け", "Ctrl+V", () => source.Paste());
            var selectAll = MenuItemFor("すべて選択", "Ctrl+A", () => source.SelectAll());

            var menu = new ContextMenu
            {
                ItemsSource = new Control[] { undo, redo, new Separator(), cut, copy, paste, new Separator(), selectAll },
            };

            // 使えないものは開くたびに灰色にする (読み取り専用のときの切り取りなど)。
            menu.Opening += (s, e) =>
            {
                undo.IsEnabled = source.CanUndo;
                redo.IsEnabled = source.CanRedo;
                cut.IsEnabled = source.CanCut;
                copy.IsEnabled = source.CanCopy;
                paste.IsEnabled = source.CanPaste;
                selectAll.IsEnabled = source.CanSelectAll;
            };

            return menu;
        }

        static MenuItem MenuItemFor(string header, string gesture, Action action)
        {
            var item = new MenuItem
            {
                Header = header,
                // 表示だけ。キー操作そのものはエディタが受け持っている。
                InputGesture = Avalonia.Input.KeyGesture.Parse(gesture),
            };
            item.Click += (s, e) => action();
            return item;
        }

        void CloseDocument()
        {
            if (documentId == null || documentHost == null) return;

            try { documentHost.CloseDocument(documentId); }
            catch (Exception ex) { Console.WriteLine("エディタの文書を閉じられません: {0}", ex.Message); }

            documentId = null;
            documentHost = null;
        }

        public void Build(StackPanel parent)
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

            // 木に入ってから繋ぐ。待たない。
            _ = SetUpEditorAsync();

            parent.Children.Add(new TextBlock
            {
                Text = "読み込むファイル (空なら上の内容を使う。相対パスは設定ファイルと同じ場所から)",
                TextWrapping = TextWrapping.Wrap,
            });
            parent.Children.Add(path);

            var fileButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            fileButtons.Children.Add(browseButton);
            fileButtons.Children.Add(exportButton);
            fileButtons.Children.Add(openButton);
            fileButtons.Children.Add(inlineButton);
            parent.Children.Add(fileButtons);

            parent.Children.Add(new TextBlock { Text = "打ち切りまでの時間 (ミリ秒)" });
            parent.Children.Add(timeout);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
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

            // **読み取り専用のまま流し込むと入らない。** 外部ファイルのときは
            // UpdateMode が先に IsReadOnly を立てているので、ここで一時的に外す
            // (実機で踏んだ。ファイルを指定するとエディタが空になった)。
            bool wasReadOnly = source.IsReadOnly;

            suppressWrite = true;
            source.IsReadOnly = false;
            try { source.Text = text ?? ""; }
            finally
            {
                source.IsReadOnly = wasReadOnly;
                suppressWrite = false;
            }

            if (error != null) output.Text = error;
        }

        void OnReloaded()
        {
            // ファイルの見張りは別スレッドから来る。表示を触る前に UI へ寄せる。
            Dispatcher.UIThread.Post(() =>
            {
                ShowSource();
                output.Text = "ファイルが変わったので読み直しました。";
            });
        }

        // Avalonia のファイル選択は非同期 (Phase 9b)。
        async Task Browse()
        {
            string picked = await FilePicker.OpenAsync("スクリプトのファイルを選択",
                FilePicker.CSharpScript, FilePicker.Any);
            if (picked == null) return;

            // TextChanged が behaviour への反映と UpdateMode まで面倒を見る。
            path.Text = picked;
        }

        /// <summary>
        /// 今の中身をファイルに書き出して、そのファイルを読む形に切り替える。
        /// **設定の中で書き始めて、育ったら外に出す**のが自然な流れなので、
        /// その一歩を 1 ボタンにしてある。
        /// </summary>
        async Task Export()
        {
            string picked = await FilePicker.SaveAsync("スクリプトの書き出し先",
                "script.csx", "csx", FilePicker.CSharpScript, FilePicker.Any);
            if (picked == null) return;

            try
            {
                File.WriteAllText(picked, behaviour.Source ?? "");
            }
            catch (Exception ex)
            {
                output.Text = "書き出せませんでした: " + ex.Message;
                return;
            }

            path.Text = picked;
            output.Text = "書き出しました: " + picked;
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
