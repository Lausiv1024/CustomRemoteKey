using System;
using System.IO;
using System.Media;
using System.Text.Json.Serialization;

namespace CustomRemoteKey.Behaviours
{
    /// <summary>
    /// 音声ファイルを再生する。押した瞬間に鳴らし、離したときは何もしない。
    /// </summary>
    public sealed class PlaySoundBehaviour : ButtonBehaviour
    {
        public const string KindName = "playsound";

        [JsonIgnore]
        public override string Kind => KindName;

        public string AudioFilePath { get; set; }

        public override void OnPressed()
        {
            if (string.IsNullOrEmpty(AudioFilePath) || !File.Exists(AudioFilePath))
                return;

            try
            {
                // SoundPlayer は WAV のみ。他形式は Phase 7 で対応を検討する。
                var player = new SoundPlayer(AudioFilePath);
                player.Play();
            }
            catch (Exception ex)
            {
                Console.WriteLine("音声の再生に失敗: {0}", ex.Message);
            }
        }

        public override void OnReleased()
        {
        }
    }
}
