using Avalonia.Controls;
using Avalonia.Media;
using CustomRemoteKey.Ui;
using System.Threading.Tasks;

namespace CustomRemoteKey.Behaviours.Views
{
    /// <summary>
    /// 「アプリ / ファイルを開く」の設定UI。
    ///
    /// 開くものは直接打ってもよい (URL やフォルダを選ぶダイアログは出せないため)。
    /// exe を選びたいときのために参照ボタンも置く。
    ///
    /// <para><b>スタートメニューのアプリ一覧からも選べる</b>
    /// (<see cref="AppPicker"/>)。MS Store などのパッケージアプリは
    /// exe を直接指定しても起動できないので、こちらから選ぶ。
    /// 選ぶと <c>shell:AppsFolder\&lt;AppUserModelID&gt;</c> が入る。</para>
    /// </summary>
    public sealed class LaunchBehaviourView : IBehaviourView
    {
        readonly LaunchBehaviour behaviour;

        readonly TextBox target = new TextBox();
        readonly TextBox arguments = new TextBox();
        readonly TextBox workingDirectory = new TextBox();
        readonly Button browseButton = new Button();
        readonly Button pickAppButton = new Button();
        readonly Button testButton = new Button();
        readonly TextBlock result = new TextBlock { TextWrapping = TextWrapping.Wrap };

        public LaunchBehaviourView(LaunchBehaviour behaviour)
        {
            this.behaviour = behaviour;

            target.Text = behaviour.Target ?? "";
            target.TextChanged += (s, e) =>
            {
                behaviour.Target = target.Text;
                MainWindow.Instance?.MarkConfigDirty();
            };

            arguments.Text = behaviour.Arguments ?? "";
            arguments.TextChanged += (s, e) =>
            {
                behaviour.Arguments = arguments.Text;
                MainWindow.Instance?.MarkConfigDirty();
            };

            workingDirectory.Text = behaviour.WorkingDirectory ?? "";
            workingDirectory.TextChanged += (s, e) =>
            {
                behaviour.WorkingDirectory = workingDirectory.Text;
                MainWindow.Instance?.MarkConfigDirty();
            };

            browseButton.Content = "参照...";
            browseButton.Click += (s, e) => _ = Browse();

            pickAppButton.Content = "アプリ一覧から選ぶ...";
            pickAppButton.Click += (s, e) => _ = PickApp();

            testButton.Content = "試しに開く";
            testButton.Click += (s, e) =>
                result.Text = behaviour.Launch() ? "開きました。" : "開けませんでした。";
        }

        public void Build(StackPanel parent)
        {
            parent.Children.Add(new TextBlock { Text = "開くもの (exe / 文書 / フォルダ / URL)" });
            parent.Children.Add(target);

            var pickers = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 8,
            };
            pickers.Children.Add(pickAppButton);
            pickers.Children.Add(browseButton);
            parent.Children.Add(pickers);

            parent.Children.Add(new TextBlock
            {
                Text = "引数 (省略可。アプリ一覧から選んだものには渡らないことがあります)",
                TextWrapping = TextWrapping.Wrap,
            });
            parent.Children.Add(arguments);

            parent.Children.Add(new TextBlock { Text = "作業フォルダ (省略可)" });
            parent.Children.Add(workingDirectory);

            parent.Children.Add(testButton);
            parent.Children.Add(result);
        }

        // Avalonia のファイル選択は非同期 (Phase 9b)。
        async Task Browse()
        {
            string picked = await FilePicker.OpenAsync("開くものを選択",
                FilePicker.Executables, FilePicker.Any);
            if (picked == null) return;

            // TextChanged が拾って behaviour と MarkConfigDirty まで面倒を見る。
            target.Text = picked;
        }

        async Task PickApp()
        {
            var picked = await AppPicker.ShowAsync(MainWindow.Instance);
            if (picked == null) return;

            target.Text = picked.Target;
            result.Text = $"「{picked.Name}」を選びました。";
        }
    }
}
