using CustomRemoteKey.Native;
using System;
using System.Text.Json.Serialization;

namespace CustomRemoteKey.Behaviours
{
    /// <summary>
    /// システムの音量 (Phase 6e)。
    ///
    /// **相対操作だけを受け付ける。** 以前は絶対値スライダー (ツマミの位置が
    /// そのまま音量) にも対応していたが、触れた瞬間にその位置の音量へ飛ぶので、
    /// 誤タッチで最大音量になる危険があり廃止した。今は今の音量に差分を足すだけ。
    ///
    /// 現在の音量は PhoneStateSynchronizer が 0x15 で送り、スマホは
    /// 相対バーの背景に表示するだけに使う (操作の基準にはしない)。
    /// </summary>
    public sealed class VolumeSliderBehaviour : SliderBehaviour
    {
        public const string KindName = "volume";

        [JsonIgnore]
        public override string Kind => KindName;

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
