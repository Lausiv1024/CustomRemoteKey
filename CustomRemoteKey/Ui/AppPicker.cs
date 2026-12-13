using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CustomRemoteKey.Native;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace CustomRemoteKey.Ui
{
    /// <summary>
    /// スタートメニューのアプリ一覧から 1 つ選ばせる。
    ///
    /// <para>一覧は <see cref="StartApps"/> から取る。400 件ほどになるので、
    /// <b>名前で絞り込める</b>ようにしてある。開いた時点で絞り込み欄に
    /// 入力が向くので、そのまま打てばよい。</para>
    ///
    /// <para><see cref="ConfirmDialog"/> と同じく、パッケージを足さずに
    /// その場で組む。</para>
    /// </summary>
    public static class AppPicker
    {
        /// <summary>選ばれたアプリ。選ばなければ null。</summary>
        public static async Task<StartApps.Entry> ShowAsync(Window owner)
        {
            if (owner == null) return null;

            var filter = new TextBox { PlaceholderText = "名前で絞り込む" };
            var status = new TextBlock { Text = "読み込み中...", Opacity = 0.7 };

            var list = new ListBox
            {
                Height = 380,
                ItemTemplate = new FuncDataTemplate<StartApps.Entry>((entry, _) =>
                {
                    var row = new StackPanel { Spacing = 0 };
                    row.Children.Add(new TextBlock { Text = entry?.Name });
                    row.Children.Add(new TextBlock
                    {
                        Text = entry?.AppId,
                        FontSize = 11,
                        Opacity = 0.6,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    });
                    return row;
                }),
            };

            var ok = new Button { Content = "選ぶ", Width = 110, IsEnabled = false };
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

            var body = new StackPanel { Spacing = 10, Margin = new Thickness(20) };
            body.Children.Add(filter);
            body.Children.Add(list);
            body.Children.Add(status);
            body.Children.Add(buttons);

            var dialog = new Window
            {
                Title = "アプリ一覧から選ぶ",
                Width = 520,
                SizeToContent = SizeToContent.Height,
                CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false,
                Content = body,
            };

            IReadOnlyList<StartApps.Entry> all = Array.Empty<StartApps.Entry>();

            void Refilter()
            {
                string word = filter.Text?.Trim() ?? "";
                var shown = word.Length == 0
                    ? all
                    : all.Where(e =>
                            e.Name.Contains(word, StringComparison.CurrentCultureIgnoreCase) ||
                            e.AppId.Contains(word, StringComparison.OrdinalIgnoreCase))
                        .ToList();

                list.ItemsSource = shown;
                status.Text = $"{shown.Count} 件";
                if (shown.Count > 0) list.SelectedIndex = 0;
            }

            void Accept()
            {
                if (list.SelectedItem is StartApps.Entry entry)
                    dialog.Close(entry);
            }

            filter.TextChanged += (s, e) => Refilter();
            list.SelectionChanged += (s, e) => ok.IsEnabled = list.SelectedItem != null;
            list.DoubleTapped += (s, e) => Accept();
            ok.Click += (s, e) => Accept();
            cancel.Click += (s, e) => dialog.Close(null);

            // 絞り込み欄から上下キーで候補を動かし、Enter で決める。
            // マウスに持ち替えずに選べるように。
            dialog.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { Accept(); e.Handled = true; }
                else if (e.Key == Key.Escape) { dialog.Close(null); e.Handled = true; }
                else if (e.Source == filter && (e.Key == Key.Down || e.Key == Key.Up))
                {
                    int count = list.ItemCount;
                    if (count == 0) return;
                    int next = list.SelectedIndex + (e.Key == Key.Down ? 1 : -1);
                    list.SelectedIndex = Math.Clamp(next, 0, count - 1);
                    list.ScrollIntoView(list.SelectedIndex);
                    e.Handled = true;
                }
            };

            dialog.Opened += async (s, e) =>
            {
                filter.Focus();
                all = await StartApps.LoadAsync();
                if (all.Count == 0)
                {
                    status.Text = "アプリ一覧を取得できませんでした。";
                    return;
                }
                Refilter();
            };

            return await dialog.ShowDialog<StartApps.Entry>(owner);
        }
    }
}
