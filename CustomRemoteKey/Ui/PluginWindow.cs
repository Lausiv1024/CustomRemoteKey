using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using CustomRemoteKey.Plugins;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace CustomRemoteKey.Ui
{
    /// <summary>
    /// プラグインの設定画面 (Phase 10c)。
    ///
    /// <para><b>プラグインの UI コードは 1 行も動かない。</b>
    /// プラグインが出した <see cref="PluginSetting"/> の並びを見て、
    /// ここが描く。だから本体の UI を入れ替えてもプラグインは壊れない
    /// (Phase 9 で Behaviour 層に同じ線を引いて実際に効いた)。</para>
    ///
    /// <para><b>読み込めなかったものも出す。</b>「置いたのに出てこない」が
    /// 一番困るので、理由をここで見せる (Phase 10a)。</para>
    /// </summary>
    public sealed class PluginWindow : Window
    {
        readonly Model.AppConfig config;
        readonly Action onChanged;

        public PluginWindow(Model.AppConfig config, Action onChanged)
        {
            this.config = config;
            this.onChanged = onChanged;

            Title = "プラグイン";
            Width = 560;
            Height = 620;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var panel = new StackPanel { Margin = new Avalonia.Thickness(16), Spacing = 12 };
            Build(panel);

            Content = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = panel,
            };
        }

        void Build(StackPanel parent)
        {
            parent.Children.Add(new TextBlock
            {
                Text = "置き場: " + PluginLoader.DirectoryPath,
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.7,
            });

            if (PluginLoader.Plugins.Count == 0 && PluginLoader.Failures.Count == 0)
            {
                parent.Children.Add(new TextBlock
                {
                    Text = "プラグインは置かれていません。"
                         + " 上のフォルダに <名前>\\plugin.json と dll を置いて、"
                         + "アプリを開き直してください。",
                    TextWrapping = TextWrapping.Wrap,
                });
                return;
            }

            foreach (var plugin in PluginLoader.Plugins) BuildPlugin(parent, plugin);

            if (PluginLoader.Failures.Count == 0) return;

            parent.Children.Add(new Separator());
            parent.Children.Add(new TextBlock
            {
                Text = "読み込めなかったもの",
                FontWeight = FontWeight.Bold,
            });

            foreach (var failure in PluginLoader.Failures)
            {
                parent.Children.Add(new TextBlock
                {
                    Text = failure.Name + ": " + failure.Reason,
                    TextWrapping = TextWrapping.Wrap,
                    Opacity = 0.8,
                });
            }
        }

        void BuildPlugin(StackPanel parent, LoadedPlugin plugin)
        {
            parent.Children.Add(new Separator());
            parent.Children.Add(new TextBlock
            {
                Text = plugin.DisplayName,
                FontWeight = FontWeight.Bold,
            });
            parent.Children.Add(new TextBlock
            {
                Text = plugin.Name + " 版 " + (plugin.Manifest.Version ?? "?"),
                Opacity = 0.7,
            });

            var settings = PluginSettingsStore.Describe(plugin);
            if (settings.Count == 0)
            {
                parent.Children.Add(new TextBlock
                {
                    Text = "設定はありません。",
                    Opacity = 0.7,
                });
                return;
            }

            var values = PluginSettingsStore.Effective(plugin, config);

            foreach (var setting in settings)
            {
                if (string.IsNullOrEmpty(setting.Key)) continue;
                BuildSetting(parent, plugin, setting, values);
            }
        }

        void BuildSetting(StackPanel parent, LoadedPlugin plugin,
            PluginSetting setting, Dictionary<string, string> values)
        {
            string current = values.TryGetValue(setting.Key, out string v) ? v : (setting.Default ?? "");

            if (setting.Kind != PluginSettingKind.Toggle)
            {
                parent.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrEmpty(setting.Label) ? setting.Key : setting.Label,
                    TextWrapping = TextWrapping.Wrap,
                });
            }

            switch (setting.Kind)
            {
                case PluginSettingKind.Toggle:
                    var check = new CheckBox
                    {
                        Content = string.IsNullOrEmpty(setting.Label) ? setting.Key : setting.Label,
                        IsChecked = IsTrue(current),
                    };
                    check.IsCheckedChanged += (s, e) =>
                        Save(plugin, setting.Key, check.IsChecked == true ? "true" : "false", values);
                    parent.Children.Add(check);
                    break;

                case PluginSettingKind.Choice:
                    var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
                    var choices = setting.Choices ?? Array.Empty<string>();
                    foreach (string choice in choices) combo.Items.Add(choice);
                    combo.SelectedItem = current;
                    combo.SelectionChanged += (s, e) =>
                        Save(plugin, setting.Key, combo.SelectedItem as string ?? "", values);
                    parent.Children.Add(combo);
                    break;

                case PluginSettingKind.File:
                    var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                    var pathBox = new TextBox { Text = current };
                    pathBox.TextChanged += (s, e) => Save(plugin, setting.Key, pathBox.Text, values);
                    var browse = new Button { Content = "選ぶ...", Margin = new Avalonia.Thickness(8, 0, 0, 0) };
                    browse.Click += (s, e) => _ = Browse(pathBox);
                    Grid.SetColumn(browse, 1);
                    row.Children.Add(pathBox);
                    row.Children.Add(browse);
                    parent.Children.Add(row);
                    break;

                default:
                    // Text / Secret / Number、そして**本体が知らない種類**もここ。
                    // 描けないより、素の入力欄でも触れる方がまし。
                    var box = new TextBox
                    {
                        Text = current,
                        // Secret は伏せる。**保存は平文**なので、そのことは
                        // 契約側のコメントに書いてある。
                        PasswordChar = setting.Kind == PluginSettingKind.Secret ? '●' : '\0',
                    };
                    box.TextChanged += (s, e) => Save(plugin, setting.Key, box.Text, values);
                    parent.Children.Add(box);
                    break;
            }

            if (string.IsNullOrEmpty(setting.Description)) return;

            parent.Children.Add(new TextBlock
            {
                Text = setting.Description,
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.7,
            });
        }

        async Task Browse(TextBox target)
        {
            string picked = await FilePicker.OpenAsync("ファイルを選択", FilePicker.Any);
            if (picked == null) return;

            // TextChanged が保存まで面倒を見る。
            target.Text = picked;
        }

        static bool IsTrue(string value) =>
            string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// 1 文字打つたびに保存してプラグインに渡す。
        ///
        /// **設定ファイルの書き込みは MainWindow が間引く** ので、
        /// ここで打つたびにディスクを叩くことにはならない
        /// (`MarkConfigDirty`、Phase 9b で 2244 回書いた反省の仕組み)。
        /// </summary>
        void Save(LoadedPlugin plugin, string key, string value, Dictionary<string, string> values)
        {
            values[key] = value ?? "";
            PluginSettingsStore.Set(config, plugin.Name, key, value);
            PluginSettingsStore.Apply(plugin, values);
            onChanged?.Invoke();
        }
    }
}
