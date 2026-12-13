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
    }
}
