using Microsoft.Win32;
using ModernWpf.Controls;
using System.Windows;
using System.Windows.Controls;

namespace CustomRemoteKey.Behaviours.Views
{
    /// <summary>
    /// 「アプリ / ファイルを開く」の設定UI。
    ///
    /// 開くものは直接打ってもよい (URL やフォルダを選ぶダイアログは出せないため)。
    /// exe を選びたいときのために参照ボタンも置く。
    /// </summary>
    public sealed class LaunchBehaviourView : IBehaviourView
    {
        readonly LaunchBehaviour behaviour;

        readonly TextBox target = new TextBox();
        readonly TextBox arguments = new TextBox();
        readonly TextBox workingDirectory = new TextBox();
        readonly Button browseButton = new Button();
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
            browseButton.Click += (s, e) => Browse();

            testButton.Content = "試しに開く";
            testButton.Click += (s, e) =>
                result.Text = behaviour.Launch() ? "開きました。" : "開けませんでした。";
        }

        public void Build(SimpleStackPanel parent)
        {
            parent.Children.Add(new TextBlock { Text = "開くもの (exe / 文書 / フォルダ / URL)" });
            parent.Children.Add(target);
            parent.Children.Add(browseButton);

            parent.Children.Add(new TextBlock { Text = "引数 (省略可)" });
            parent.Children.Add(arguments);

            parent.Children.Add(new TextBlock { Text = "作業フォルダ (省略可)" });
            parent.Children.Add(workingDirectory);

            parent.Children.Add(testButton);
            parent.Children.Add(result);
        }

        void Browse()
        {
            var dialog = new OpenFileDialog
            {
                Title = "開くものを選択",
                Filter = "実行ファイル (*.exe;*.bat;*.cmd)|*.exe;*.bat;*.cmd"
                         + "|すべてのファイル (*.*)|*.*",
            };
            if (dialog.ShowDialog() != true) return;

            // TextChanged が拾って behaviour と MarkConfigDirty まで面倒を見る。
            target.Text = dialog.FileName;
        }
    }
}
