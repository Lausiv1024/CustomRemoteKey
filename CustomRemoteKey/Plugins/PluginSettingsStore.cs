using System;
using System.Collections.Generic;
using System.Linq;

namespace CustomRemoteKey.Plugins
{
    /// <summary>
    /// プラグインの設定の出し入れ (Phase 10c)。
    ///
    /// <para>保存先は <c>config.json</c> の <c>Plugins</c>。
    /// **プラグインごとに別のファイルにはしない。**
    /// 設定を 1 つ持ち出せば全部持ち出せる、という今の形を崩さないため
    /// (バックアップが 1 ファイルで済む)。</para>
    /// </summary>
    public static class PluginSettingsStore
    {
        /// <summary>
        /// 保存済みの値に既定値を重ねたものを返す。
        /// **プラグインには常に全部の鍵が揃った形で渡す。**
        /// 「入っていないかもしれない」をプラグイン側に配らせない。
        /// </summary>
        public static Dictionary<string, string> Effective(LoadedPlugin plugin, Model.AppConfig config)
        {
            var values = new Dictionary<string, string>();

            foreach (var setting in Describe(plugin))
            {
                if (string.IsNullOrEmpty(setting.Key)) continue;
                values[setting.Key] = setting.Default ?? "";
            }

            if (config?.Plugins != null
                && config.Plugins.TryGetValue(plugin.Name, out var saved) && saved != null)
            {
                foreach (var pair in saved)
                {
                    // **スキーマから消えた鍵も残して渡す。** プラグインが
                    // 項目を出し入れしている途中で値を落とさないため。
                    values[pair.Key] = pair.Value;
                }
            }

            return values;
        }

        /// <summary>
        /// 訊きたいことを取る。設定を持たないプラグインでは空。
        /// **プラグインが例外を投げても本体は止まらない。**
        /// </summary>
        public static IReadOnlyList<PluginSetting> Describe(LoadedPlugin plugin)
        {
            if (!(plugin?.Instance is IPluginSettings settings)) return Array.Empty<PluginSetting>();

            try
            {
                return settings.Describe() ?? (IReadOnlyList<PluginSetting>)Array.Empty<PluginSetting>();
            }
            catch (Exception ex)
            {
                plugin.Log("設定の項目を取れません: " + ex.Message);
                return Array.Empty<PluginSetting>();
            }
        }

        /// <summary>
        /// 値をプラグインに渡す。**設定を持たないプラグインには何もしない。**
        /// </summary>
        public static void Apply(LoadedPlugin plugin, IReadOnlyDictionary<string, string> values)
        {
            if (!(plugin?.Instance is IPluginSettings settings)) return;

            try
            {
                settings.Apply(values);
            }
            catch (Exception ex)
            {
                // 設定が効かないだけ。本体もプラグインも動かし続ける。
                plugin.Log("設定を反映できません: " + ex.Message);
            }
        }

        /// <summary>
        /// 保存済みの値を全プラグインに配る。**起動時に 1 度呼ぶ。**
        /// これを忘れると、設定画面を開くまで設定が効かない。
        /// </summary>
        public static void ApplyAll(Model.AppConfig config)
        {
            foreach (var plugin in PluginLoader.Plugins)
                Apply(plugin, Effective(plugin, config));
        }

        /// <summary>1 つ書き換えて保存用の形に入れる。</summary>
        public static void Set(Model.AppConfig config, string pluginName, string key, string value)
        {
            if (config.Plugins == null)
                config.Plugins = new Dictionary<string, Dictionary<string, string>>();

            if (!config.Plugins.TryGetValue(pluginName, out var values) || values == null)
                config.Plugins[pluginName] = values = new Dictionary<string, string>();

            values[key] = value ?? "";
        }

        /// <summary>設定を持つプラグインだけ。設定画面の一覧に使う。</summary>
        public static IEnumerable<LoadedPlugin> WithSettings() =>
            PluginLoader.Plugins.Where(p => p.Instance is IPluginSettings);
    }
}
