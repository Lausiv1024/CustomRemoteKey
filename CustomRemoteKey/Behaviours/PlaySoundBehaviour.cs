using CustomRemoteKey.Native;
using System;
using System.Text.Json.Serialization;

namespace CustomRemoteKey.Behaviours
{
    /// <summary>
    /// 音声ファイルを再生する。押した瞬間に鳴らし、離したときは何もしない。
    ///
    /// **持つのはパスと音量だけ。** 再生の実体は <see cref="SoundPlayback"/> に
    /// 閉じ込めてある (BehaviourBase の「UI に依存しないこと」を守るため)。
    /// </summary>
    public sealed class PlaySoundBehaviour : ButtonBehaviour, IDisposable
    {
        public const string KindName = "playsound";

        [JsonIgnore]
        public override string Kind => KindName;

        public string AudioFilePath { get; set; }

        /// <summary>
        /// 音量 (0〜100)。
        ///
        /// **既定は 100 でなければならない。** Phase 7 で足したプロパティなので
        /// それ以前の設定ファイルには入っておらず、既定が 0 だと
        /// 今まで鳴っていた音が黙って鳴らなくなる。
        /// </summary>
        public int Volume { get; set; } = 100;

        readonly SoundPlayback playback = new SoundPlayback();

        public override void OnPressed() => playback.Play(AudioFilePath, Volume);

        public override void OnReleased()
        {
            // 押している間だけ鳴らす作りにはしない。効果音は押した瞬間に
            // 鳴り切ってほしいもので、指を離した長さとは関係がない。
        }

        /// <summary>設定画面の「試しに鳴らす」から呼ぶ。</summary>
        public void Preview() => playback.Play(AudioFilePath, Volume);

        /// <summary>試聴を止める。</summary>
        public void StopPreview() => playback.Stop();

        public void Dispose() => playback.Dispose();
    }
}
