using System.Text.Json.Serialization;

namespace CustomRemoteKey.Behaviours
{
    /// <summary>
    /// ボタン / スライダーに割り当てる動作の基底。
    ///
    /// **UI に依存しないこと。** 設定UIの構築は Behaviours/Views/ 側の責務。
    /// ここに WPF の型を持ち込むと、シリアライズできなくなり Avalonia 移行も塞ぐ。
    /// </summary>
    public abstract class BehaviourBase
    {
        /// <summary>設定ファイル上の種別名。Registry のキーと一致させる。</summary>
        [JsonIgnore]
        public abstract string Kind { get; }
    }

    /// <summary>
    /// ボタンに割り当てる動作。
    /// 多態シリアライズの属性は、プロパティの宣言型であるこのクラスに付ける必要がある
    /// (BehaviourBase 側に付けても効かない)。
    /// </summary>
    [JsonPolymorphic]
    [JsonDerivedType(typeof(HotKeyBehaviour), HotKeyBehaviour.KindName)]
    [JsonDerivedType(typeof(PlaySoundBehaviour), PlaySoundBehaviour.KindName)]
    [JsonDerivedType(typeof(LaunchBehaviour), LaunchBehaviour.KindName)]
    [JsonDerivedType(typeof(TypeTextBehaviour), TypeTextBehaviour.KindName)]
    [JsonDerivedType(typeof(ScriptBehaviour), ScriptBehaviour.KindName)]
    public abstract class ButtonBehaviour : BehaviourBase
    {
        public abstract void OnPressed();

        public abstract void OnReleased();

        /// <summary>
        /// 誰のどのボタンかを添えて呼ぶ版 (Phase 8)。
        ///
        /// **既定は文脈を捨てて元の版に流す。** ホットキーも音声再生も
        /// 押した相手を知る必要がないので、既存の Behaviour は書き換えずに済む。
        /// スクリプトだけがこれを受け取り、<c>crk.Profile()</c> の宛先に使う。
        /// </summary>
        public virtual void OnPressed(ButtonContext context) => OnPressed();

        public virtual void OnReleased(ButtonContext context) => OnReleased();
    }

    /// <summary>
    /// スライダーに割り当てる動作。
    /// 絶対値スライダーは <see cref="OnAbsolute"/>、相対値スライダーは <see cref="OnDelta"/> が呼ばれる。
    ///
    /// ButtonBehaviour と同じく、多態シリアライズの属性は
    /// **プロパティの宣言型であるこのクラスに付ける** (BehaviourBase では効かない)。
    /// </summary>
    [JsonPolymorphic]
    [JsonDerivedType(typeof(VolumeSliderBehaviour), VolumeSliderBehaviour.KindName)]
    [JsonDerivedType(typeof(ScrollSliderBehaviour), ScrollSliderBehaviour.KindName)]
    public abstract class SliderBehaviour : BehaviourBase
    {
        public abstract void OnAbsolute(byte value);

        public abstract void OnDelta(sbyte delta);
    }
}
