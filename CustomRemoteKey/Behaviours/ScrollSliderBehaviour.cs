using System.Text.Json.Serialization;

namespace CustomRemoteKey.Behaviours
{
    /// <summary>
    /// 相対ジェスチャーのdeltaはマウスホイールのノッチ数。
    /// カーソルは動かさないので、**カーソルの下にあるウィンドウ**が受け取る。
    /// </summary>
    public sealed class ScrollSliderBehaviour : SliderBehaviour
    {
        public const string KindName = "scroll";

        [JsonIgnore]
        public override string Kind => KindName;

        public override void OnDelta(sbyte delta)
        {
            // 右へ動かす正方向を既存の正のホイール方向（上スクロール）へ渡す。
            WinAPI.MouseWheel(delta);
        }

        /// <summary>
        /// 絶対値スライダーに割り当てられたとき。
        ///
        /// **何もしない。** ツマミの絶対位置とスクロール量には対応が無く、
        /// 「位置 128 = どこまでスクロール」を決めようが無い。
        /// 設定 UI で選べてしまうのは避けられないので、ここで黙って落とす。
        /// </summary>
        public override void OnAbsolute(byte value)
        {
        }
    }
}
