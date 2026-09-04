using Microsoft.Win32;
using ModernWpf.Controls;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace CustomRemoteKey.Behaviours.Views
{
    /// <summary>
    /// 音声再生の設定UI。ファイル・音量・試聴。
    ///
    /// **「試しに鳴らす」は必須。** これが無いと、音量が適当かどうかを
    /// 確かめるのにスマホを取って押しに行くことになる。
    /// </summary>
    public sealed class PlaySoundBehaviourView : IBehaviourView
    {
        readonly PlaySoundBehaviour behaviour;
        readonly Button selectButton = new Button();
        readonly TextBlock filePath = new TextBlock { TextWrapping = TextWrapping.Wrap };
        readonly TextBlock volumeLabel = new TextBlock();
        readonly Slider volumeSlider = new Slider { Minimum = 0, Maximum = 100 };
        readonly Button previewButton = new Button();
        readonly Button stopButton = new Button();

        public PlaySoundBehaviourView(PlaySoundBehaviour behaviour)
        {
            this.behaviour = behaviour;

            selectButton.Content = "音声ファイルを選択";
            selectButton.Click += (s, e) => SelectFile();

            volumeSlider.Value = behaviour.Volume;
            volumeSlider.ValueChanged += (s, e) =>
            {
                int value = (int)e.NewValue;
                if (behaviour.Volume == value) return;

                behaviour.Volume = value;
                UpdateVolumeLabel();
                MainWindow.Instance?.MarkConfigDirty();
            };

            previewButton.Content = "試しに鳴らす";
            previewButton.Click += (s, e) => behaviour.Preview();

            stopButton.Content = "止める";
            stopButton.Click += (s, e) => behaviour.StopPreview();

            // 設定画面から離れるときに鳴りっぱなしにしない。
            previewButton.Unloaded += (s, e) => behaviour.StopPreview();

            UpdateFilePath();
            UpdateVolumeLabel();
        }

        public void Build(SimpleStackPanel parent)
        {
            parent.Children.Add(selectButton);
            parent.Children.Add(filePath);
            parent.Children.Add(volumeLabel);
            parent.Children.Add(volumeSlider);

            var buttons = new SimpleStackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
            };
            buttons.Children.Add(previewButton);
            buttons.Children.Add(stopButton);
            parent.Children.Add(buttons);
        }

        void SelectFile()
        {
            var dialog = new OpenFileDialog
            {
                Title = "音声ファイルを選択",

                // Phase 7 で WinRT の MediaPlayer に載せ替えたので、
                // WAV 以外も鳴る。
                Filter = "音声ファイル (*.mp3;*.wav;*.wma;*.m4a;*.aac;*.flac)"
                         + "|*.mp3;*.wav;*.wma;*.m4a;*.aac;*.flac"
                         + "|すべてのファイル (*.*)|*.*",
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

        void UpdateVolumeLabel() => volumeLabel.Text = "音量：" + behaviour.Volume + "%";
    }
}
