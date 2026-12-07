using System.Text.Json.Serialization;

namespace CustomRemoteKey.Plugins
{
    /// <summary>
    /// プラグインのフォルダに置く <c>plugin.json</c> (Phase 10a)。
    ///
    /// <para><b>dll を読む前にこれを読む。</b>版が合わないプラグインを
    /// 読み込んでから気づくのでは遅い (読み込んだ dll は外せない)。
    /// 名乗りだけを先に見て、合わなければ dll に触らずに断る。</para>
    ///
    /// <code>
    /// {
    ///   "Name": "obs",
    ///   "DisplayName": "OBS Studio",
    ///   "Version": "1.0.0",
    ///   "ApiVersion": 1,
    ///   "Assembly": "CrkObs.dll",
    ///   "EntryType": "CrkObs.ObsPlugin"
    /// }
    /// </code>
    /// </summary>
    public sealed class PluginManifest
    {
        /// <summary>識別子。フォルダ名と揃える。設定の保存先の鍵にもなる。</summary>
        public string Name { get; set; }

        /// <summary>人が読む名前。無ければ <see cref="Name"/> を使う。</summary>
        public string DisplayName { get; set; }

        /// <summary>プラグイン自身の版。本体は中身を見ない (表示とログのため)。</summary>
        public string Version { get; set; }

        /// <summary>
        /// 名乗る API の版。<see cref="CustomRemoteKey.Plugins.PluginApi.Version"/>
        /// と一致しなければ読み込まない。
        /// </summary>
        public int ApiVersion { get; set; }

        /// <summary>フォルダの中の dll のファイル名。</summary>
        public string Assembly { get; set; }

        /// <summary>
        /// 入口の型の完全名。**省いてよい。**
        /// 省いたときは本体が <c>ICrkPlugin</c> を実装した型を探す。
        /// 書いてあれば探さずに済むので、起動が少しだけ速く、
        /// 間違いも「その型が無い」という分かりやすい形で出る。
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string EntryType { get; set; }
    }
}
