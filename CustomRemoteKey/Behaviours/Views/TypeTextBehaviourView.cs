using ModernWpf.Controls;
using System.Windows;
using System.Windows.Controls;

namespace CustomRemoteKey.Behaviours.Views
{
    /// <summary>
    /// 「定型文の入力」の設定UI。複数行のテキストボックス 1 つ。
    ///
    /// **ここに「試しに入力」は置かない。** 押した瞬間にこのアプリ自身が
    /// 前面にいるので、打った文字がこのテキストボックスに入ってしまう。
    /// 確かめるならメモ帳などを開いてスマホから押す。
    /// </summary>
    public sealed class TypeTextBehaviourView : IBehaviourView
    {
        readonly TypeTextBehaviour behaviour;

        readonly TextBox text = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 80,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        public TypeTextBehaviourView(TypeTextBehaviour behaviour)
        {
            this.behaviour = behaviour;

            text.Text = behaviour.Text ?? "";
            text.TextChanged += (s, e) =>
            {
                behaviour.Text = text.Text;
                MainWindow.Instance?.MarkConfigDirty();
            };
        }

        public void Build(SimpleStackPanel parent)
        {
            parent.Children.Add(new TextBlock { Text = "入力する文字列 (改行は Enter として送る)" });
            parent.Children.Add(text);
        }
    }
}
