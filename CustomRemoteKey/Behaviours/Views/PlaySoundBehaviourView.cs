using Microsoft.Win32;
using ModernWpf.Controls;
using System.IO;
using System.Windows.Controls;

namespace CustomRemoteKey.Behaviours.Views
{
    /// <summary>音声再生の設定UI。ファイルを選ぶだけ。</summary>
    public sealed class PlaySoundBehaviourView : IBehaviourView
    {
        readonly PlaySoundBehaviour behaviour;
        readonly Button selectButton = new Button();
        readonly TextBlock filePath = new TextBlock { TextWrapping = System.Windows.TextWrapping.Wrap };

        public PlaySoundBehaviourView(PlaySoundBehaviour behaviour)
        {
            this.behaviour = behaviour;

            selectButton.Content = "音声ファイルを選択";
            selectButton.Click += (s, e) => SelectFile();

            UpdateFilePath();
        }

        public void Build(SimpleStackPanel parent)
        {
            parent.Children.Add(selectButton);
            parent.Children.Add(filePath);
        }

        void SelectFile()
        {
            var dialog = new OpenFileDialog
            {
                Title = "音声ファイルを選択",
                Filter = "WAV ファイル (*.wav)|*.wav|すべてのファイル (*.*)|*.*",
            };
            if (dialog.ShowDialog() != true) return;

            behaviour.AudioFilePath = dialog.FileName;
            UpdateFilePath();
            MainWindow.Instance?.MarkConfigDirty();
        }

        void UpdateFilePath()
        {
            filePath.Text = string.IsNullOrEmpty(behaviour.AudioFilePath)
                ? "ファイル：未選択"
                : "ファイル：" + Path.GetFileName(behaviour.AudioFilePath);
        }
    }
}
