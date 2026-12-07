using System;
using System.Diagnostics;
using System.Text.Json.Serialization;

namespace CustomRemoteKey.Behaviours
{
    /// <summary>
    /// アプリやファイルを開く (Phase 7)。
    ///
    /// <c>UseShellExecute = true</c> で投げるので、exe だけでなく
    /// **URL・文書・フォルダ**も同じ設定で開ける。
    ///
    /// 押しっぱなしで連続起動はしない。PC は押下中に届いた press を
    /// 「継続の合図」として扱い Behaviour を再発火しないため
    /// (Goal.md「押しっぱなし中のキープアライブ」)。
    /// </summary>
    public sealed class LaunchBehaviour : ButtonBehaviour
    {
        public const string KindName = "launch";

        [JsonIgnore]
        public override string Kind => KindName;

        /// <summary>開くもの。exe / 文書 / フォルダ / URL。</summary>
        public string Target { get; set; }

        /// <summary>コマンドライン引数。省略可。</summary>
        public string Arguments { get; set; }

        /// <summary>作業フォルダ。省略可。</summary>
        public string WorkingDirectory { get; set; }

        public override void OnPressed() => Launch();

        public override void OnReleased()
        {
        }

        /// <summary>
        /// 実際に開く。設定画面の「試しに開く」からも呼ぶ。
        /// **失敗を握り潰さない。** 綴りを間違えたときに黙って何も起きないと、
        /// ボタンが壊れているのか設定が悪いのか分からなくなる。
        /// </summary>
        public bool Launch()
        {
            if (string.IsNullOrWhiteSpace(Target)) return false;

            try
            {
                var info = new ProcessStartInfo
                {
                    FileName = Target.Trim(),

                    // これが false だと URL も文書も開けず、exe しか起動できない。
                    UseShellExecute = true,
                };

                if (!string.IsNullOrWhiteSpace(Arguments))
                    info.Arguments = Arguments;
                if (!string.IsNullOrWhiteSpace(WorkingDirectory))
                    info.WorkingDirectory = WorkingDirectory;

                Process.Start(info);

                // 押したのに何も起きないように見えるとき、発火していないのか
                // 起動先が黙っているのかを分けるために残す。
                Console.WriteLine("起動: {0} {1}", info.FileName, info.Arguments);
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine("起動に失敗: {0} ({1})", Target, ex.Message);
                return false;
            }
        }
    }
}
