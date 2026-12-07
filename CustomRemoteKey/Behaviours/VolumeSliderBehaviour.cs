using CustomRemoteKey.Native;
using System;
using System.Text.Json.Serialization;

namespace CustomRemoteKey.Behaviours
{
    /// <summary>
    /// システムの音量 (Phase 6e)。
    ///
    /// 絶対値スライダー向け。ツマミの位置がそのまま音量になり、
    /// **他のアプリが音量を変えたときは PC 側から現在値 (0x15) を送り返して
    /// ツマミを合わせる** (PhoneStateSynchronizer が現在値を送信する)。
    ///
    /// 相対値スライダーに割り当てても動くようにしてある (ジョグダイヤルで
    /// 上げ下げする使い方)。定義と実際の食い違いは RemoteInputController が弾くので、
    /// ここに届く時点で種類は合っている。
    /// </summary>
    public sealed class VolumeSliderBehaviour : SliderBehaviour
    {
        public const string KindName = "volume";

        [JsonIgnore]
        public override string Kind => KindName;

        /// <summary>
        /// 0〜255 をそのまま 0.0〜1.0 に写す。
        ///
        /// 音量のスケールは知覚上は対数だが、Windows の
        /// <c>SetMasterVolumeLevelScalar</c> が既に「音量ミキサーのつまみと
        /// 同じ曲線」を担当している。ここで別の補正を掛けると、
        /// **スマホのツマミと Windows の表示がずれる**ので線形のまま渡す。
        /// </summary>
        public override void OnAbsolute(byte value)
        {
            AudioEndpoint.SetMasterVolume(value / 255f);
        }

        /// <summary>
        /// 相対値。今の音量に差分を足す。
        /// delta は Protocol v4 の相対ノッチ数。1ノッチを音量1%として扱う。
        /// </summary>
        public override void OnDelta(sbyte delta)
        {
            if (delta == 0) return;

            float? current = AudioEndpoint.GetMasterVolume();
            if (current == null) return;

            AudioEndpoint.SetMasterVolume(current.Value + delta * DeltaScale);
        }

        /// <summary>
        /// 相対値 1 あたりの音量の変化。
        ///
        /// 30Hzの入力でも操作しやすい初期感度。
        /// </summary>
        const float DeltaScale = 0.01f;
    }
}
