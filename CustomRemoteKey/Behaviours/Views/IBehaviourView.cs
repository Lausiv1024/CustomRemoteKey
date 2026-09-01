using ModernWpf.Controls;

namespace CustomRemoteKey.Behaviours.Views
{
    /// <summary>
    /// Behaviour の設定UIを組み立てる。
    ///
    /// WPF への依存はこの層だけに閉じ込める。Phase 8 の Avalonia 移行では
    /// この実装だけを差し替え、Behaviour 本体には触らずに済むようにする。
    /// </summary>
    public interface IBehaviourView
    {
        void Build(SimpleStackPanel parent);
    }
}
