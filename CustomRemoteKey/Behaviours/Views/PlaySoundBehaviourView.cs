using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CustomRemoteKey.Ui;
using System.IO;
using System.Threading.Tasks;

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
            selectButton.Click += (s, e) => _ = SelectFile();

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

        public void Build(StackPanel parent)
        {
            parent.Children.Add(selectButton);
            parent.Children.Add(filePath);
            parent.Children.Add(volumeLabel);
            parent.Children.Add(volumeSlider);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
            };
            buttons.Children.Add(previewButton);
            buttons.Children.Add(stopButton);
            parent.Children.Add(buttons);
        }

        async Task SelectFile()
        {
            // Phase 7 で WinRT の MediaPlayer に載せ替えたので、WAV 以外も鳴る。
            string picked = await FilePicker.OpenAsync("音声ファイルを選択",
                FilePicker.Audio, FilePicker.Any);
            if (picked == null) return;

            behaviour.AudioFilePath = picked;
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
