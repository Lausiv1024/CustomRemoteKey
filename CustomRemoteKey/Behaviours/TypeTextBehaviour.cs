using System.Text.Json.Serialization;

namespace CustomRemoteKey.Behaviours
{
    /// <summary>
    /// 決めておいた文字列をキー入力として流す (Phase 7)。
    ///
    /// **キーコードには変換しない。** 変換するとキーボードレイアウトに
    /// 依存して日本語や記号が化ける。<see cref="WinAPI.SendText"/> が
    /// Unicode でそのまま送るので配列に依らない。
    /// </summary>
    public sealed class TypeTextBehaviour : ButtonBehaviour
    {
        public const string KindName = "typetext";

        [JsonIgnore]
        public override string Kind => KindName;

        /// <summary>流す文字列。改行を含めてよい。</summary>
        public string Text { get; set; }

        public override void OnPressed() => WinAPI.SendText(Text);

        public override void OnReleased()
        {
            // 押しっぱなしで連打はしない。ホットキーと違って、
            // 定型文が繰り返し入るのは事故にしかならない。
        }
    }
}
