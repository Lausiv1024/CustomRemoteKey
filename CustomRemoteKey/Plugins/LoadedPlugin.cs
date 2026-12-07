using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace CustomRemoteKey.Plugins
{
    /// <summary>
    /// 読み込めたプラグイン 1 つぶん (Phase 10a)。
    ///
    /// 読み込めなかったものは <see cref="PluginLoader.Failures"/> の方に入る。
    /// **失敗も残しておく。** 「置いたのに出てこない」ときに理由を見せられないと、
    /// プラグインを書く人が手詰まりになる。
    /// </summary>
    public sealed class LoadedPlugin : IPluginHost
    {
        internal LoadedPlugin(PluginManifest manifest, ICrkPlugin instance, Assembly assembly, string folder)
        {
            Manifest = manifest;
            Instance = instance;
            Assembly = assembly;
            Folder = folder;
        }

        public PluginManifest Manifest { get; }
        public ICrkPlugin Instance { get; }

        /// <summary>
        /// プラグインの dll。**スクリプトの参照に足す**ので持っている
        /// (Phase 10b)。エディタの補完もこれを引く。
        /// </summary>
        public Assembly Assembly { get; }

        public string Folder { get; }

        public string Name => Manifest.Name;

        /// <summary>表示名。プラグインが名乗る方を優先する。</summary>
        public string DisplayName
        {
            get
            {
                // Initialize より前に呼ばれても落ちないようにしておく。
                try
                {
                    string fromPlugin = Instance?.DisplayName;
                    if (!string.IsNullOrWhiteSpace(fromPlugin)) return fromPlugin;
                }
                catch (Exception ex)
                {
                    Log("表示名を取れません: " + ex.Message);
                }

                return string.IsNullOrWhiteSpace(Manifest.DisplayName) ? Name : Manifest.DisplayName;
            }
        }

        // ------------------------------------------------------------------
        // IPluginHost
        // ------------------------------------------------------------------

        /// <summary>
        /// このプラグインが <c>Provide</c> したもの。
        /// 鍵は**登録に使った型**で、<c>crk.Use&lt;T&gt;()</c> がこれを引く。
        /// </summary>
        internal readonly Dictionary<Type, object> Services = new Dictionary<Type, object>();

        public void Provide<TService>(TService service) where TService : class
        {
            if (service == null) throw new ArgumentNullException(nameof(service));

            // **実体の型ではなく指定された型で登録する。** スクリプトが
            // crk.Use<IObs>() と書いたときに引けるのはこちら。
            Services[typeof(TService)] = service;
            PluginLoader.Register(typeof(TService), service, this);
        }

        public void Log(string message) => Console.WriteLine("[plugin:{0}] {1}", Name, message);

        string dataDirectory;

        public string DataDirectory
        {
            get
            {
                if (dataDirectory != null) return dataDirectory;

                // 設定ファイルの隣に置く。フォルダを消せば設定ごと消える。
                string path = Path.Combine(Model.ConfigStore.DirectoryPath, "plugindata", Name);
                Directory.CreateDirectory(path);
                return dataDirectory = path;
            }
        }
    }

    /// <summary>
    /// 読み込めなかったプラグイン (Phase 10a)。
    /// **理由を捨てない。** 設定画面に出せるようにここに残す。
    /// </summary>
    public sealed class PluginFailure
    {
        public PluginFailure(string folder, string name, string reason)
        {
            Folder = folder;
            Name = name;
            Reason = reason;
        }

        public string Folder { get; }
        public string Name { get; }
        public string Reason { get; }
    }
}
