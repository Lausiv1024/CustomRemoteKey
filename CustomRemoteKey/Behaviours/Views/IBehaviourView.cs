using Avalonia.Controls;

namespace CustomRemoteKey.Behaviours.Views
{
    /// <summary>
    /// Behaviour の設定UIを組み立てる。
    ///
    /// UI フレームワークへの依存はこの層だけに閉じ込める。**その狙いどおり、
    /// Phase 9b の Avalonia 移行で触ったのはここから下だけ**で、
    /// Behaviour 本体には一切手を入れずに済んだ。
    ///
    /// ModernWpf の <c>SimpleStackPanel</c> は Avalonia の
    /// <see cref="StackPanel"/> に置き換わった (Spacing を標準で持っている)。
    /// </summary>
    public interface IBehaviourView
    {
        void Build(StackPanel parent);
    }
}
