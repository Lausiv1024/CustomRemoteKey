using System;

namespace CustomRemoteKey.Behaviours
{
    /// <summary>
    /// その押下が「どのスマホの・どのボタンか」(Phase 8)。
    ///
    /// スクリプトから面を切り替えるときに要る。**押した相手に向けて送るため**で、
    /// PC の UI で選んでいるデバイスに送ってはいけない
    /// (6c/6d で 2 回踏んだ間違い。Goal.md「デバイスごとの実行時状態」参照)。
    ///
    /// 既存の Behaviour は誰に押されたかを知る必要がないので、
    /// <see cref="ButtonBehaviour.OnPressed()"/> の側はそのまま残してある。
    /// </summary>
    public sealed class ButtonContext
    {
        public ButtonContext(Guid deviceId, int profile, int buttonId)
        {
            DeviceId = deviceId;
            Profile = profile;
            ButtonId = buttonId;
        }

        /// <summary>押したスマホ。</summary>
        public Guid DeviceId { get; }

        /// <summary>押されたときの面 (0 始まり)。</summary>
        public int Profile { get; }

        /// <summary>面の中のボタン番号 (0 始まり)。</summary>
        public int ButtonId { get; }

        public override string ToString() =>
            string.Format("{0} {1}/{2}", DeviceId, Profile, ButtonId);
    }
}
