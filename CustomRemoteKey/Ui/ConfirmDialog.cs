using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using System.Threading.Tasks;

namespace CustomRemoteKey.Ui
{
    /// <summary>
    /// OK / キャンセルの確認ダイアログ (Phase 9b)。
    ///
    /// <para>WPF の <c>MessageBox.Show</c> の置き換え。Avalonia には
    /// 相当するものが無い。**使うのは「登録の削除」の 1 か所だけ**なので、
    /// パッケージを足さずにその場で組む。</para>
    ///
    /// <para>WPF と違って**待つ側が async になる**。呼び出し元が
    /// 同期のままだと、答えを待たずに先へ進んでしまうので注意。</para>
    /// </summary>
    public static class ConfirmDialog
    {
        /// <summary>OK なら true。閉じられた場合も false。</summary>
        public static async Task<bool> ShowAsync(Window owner, string title, string message)
        {
            var text = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
            };

            var ok = new Button { Content = "OK", Width = 110 };
            var cancel = new Button { Content = "キャンセル", Width = 110 };
            ok.Classes.Add("accent");

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            buttons.Children.Add(cancel);
            buttons.Children.Add(ok);

            var body = new StackPanel { Spacing = 20, Margin = new Avalonia.Thickness(20) };
            body.Children.Add(text);
            body.Children.Add(buttons);

            var dialog = new Window
            {
                Title = title,
                Width = 460,
                SizeToContent = SizeToContent.Height,
                CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false,
                Content = body,
            };

            ok.Click += (s, e) => dialog.Close(true);
            cancel.Click += (s, e) => dialog.Close(false);

            // × で閉じられたときは null が返る。**消える方を既定にしない。**
            return await dialog.ShowDialog<bool?>(owner) == true;
        }
    }
}
