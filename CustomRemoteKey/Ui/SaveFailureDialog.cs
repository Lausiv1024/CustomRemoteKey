using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using System.Threading.Tasks;
using CustomRemoteKey.Model;

namespace CustomRemoteKey.Ui
{
    internal static class SaveFailureDialog
    {
        internal static async Task<SaveFailureChoice> ShowAsync(Window owner, string error)
        {
            var body = new StackPanel { Spacing = 16, Margin = new Thickness(20) };
            body.Children.Add(new TextBlock
            {
                Text = "設定を保存できませんでした。\n「保存せず終了」を選ぶと、今回の未保存の変更は失われます。\n\n" + error,
                TextWrapping = TextWrapping.Wrap
            });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var dialog = new Window
            {
                Title = "未保存の設定があります", Width = 560,
                SizeToContent = SizeToContent.Height, CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = body
            };
            foreach (var (label, choice) in new[]
            {
                ("終了を取り消す", SaveFailureChoice.Cancel),
                ("再試行", SaveFailureChoice.Retry),
                ("保存せず終了", SaveFailureChoice.Discard)
            })
            {
                var button = new Button { Content = label };
                button.Click += (_, _) => dialog.Close(choice);
                buttons.Children.Add(button);
            }
            body.Children.Add(buttons);
            return await dialog.ShowDialog<SaveFailureChoice?>(owner) ?? SaveFailureChoice.Cancel;
        }
    }
}
