using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;

namespace CustomRemoteKey.Plugins
{
    /// <summary>
    /// プラグインの読み込み (Phase 10a)。
    ///
    /// <para>置き場は <c>%APPDATA%\CustomRemoteKey\plugins\&lt;name&gt;\</c>。
    /// フォルダが無ければ**何もしない**。プラグインを 1 つも置いていない人に
    /// 起動時間を払わせない (Roslyn の暖機を「スクリプトがあるときだけ」に
    /// してあるのと同じ考え方)。</para>
    ///
    /// <para><b>1 つ壊れても他は読む。</b>プラグインは他人が書いたものなので、
    /// 壊れているのが普通だと思って作る。読めなかったものは
    /// <see cref="Failures"/> に理由ごと残す。</para>
    /// </summary>
    public static class PluginLoader
    {
        static readonly List<LoadedPlugin> loaded = new List<LoadedPlugin>();
        static readonly List<PluginFailure> failures = new List<PluginFailure>();

        /// <summary>読み込めたもの。</summary>
        public static ReadOnlyCollection<LoadedPlugin> Plugins { get; } = loaded.AsReadOnly();

        /// <summary>読み込めなかったものと、その理由。</summary>
        public static ReadOnlyCollection<PluginFailure> Failures { get; } = failures.AsReadOnly();

        public static string DirectoryPath =>
            Path.Combine(Model.ConfigStore.DirectoryPath, "plugins");

        static readonly JsonSerializerOptions ManifestOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        // ------------------------------------------------------------------
        // Provide したものの引き当て (crk.Use<T>() が引く。Phase 10b)
        // ------------------------------------------------------------------

        static readonly Dictionary<Type, object> services = new Dictionary<Type, object>();
        static readonly Dictionary<Type, LoadedPlugin> owners = new Dictionary<Type, LoadedPlugin>();

        /// <summary>既定の ALC へ橋を架けたアセンブリ名 → 架けたプラグイン名。</summary>
        static readonly Dictionary<string, string> bridged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        internal static void Register(Type contract, object service, LoadedPlugin owner)
        {
            if (services.TryGetValue(contract, out object existing) && !ReferenceEquals(existing, service))
            {
                // 先に登録した方を残す。**後から上書きさせない。**
                // どちらが勝つかが読み込み順で変わると、追いにくい壊れ方をする。
                owner.Log(string.Format(
                    "{0} は {1} が先に登録しているので、こちらは登録しません。",
                    contract.FullName, owners[contract].Name));
                return;
            }

            services[contract] = service;
            owners[contract] = owner;
        }

        /// <summary>
        /// 登録されたものを引く。無ければ null。
        /// **例外にするのは呼ぶ側** (<c>crk.Use&lt;T&gt;()</c>)。
        /// そちらの方が、書いた人に見せる言葉を選べる。
        /// </summary>
        public static object Find(Type contract) =>
            contract != null && services.TryGetValue(contract, out object found) ? found : null;

        // ------------------------------------------------------------------
        // 読み込み
        // ------------------------------------------------------------------

        /// <summary>
        /// 全部読む。**起動時に 1 度だけ呼ぶ。**
        /// 読み込んだ dll は外せないので、2 度目は何もしない。
        /// </summary>
        /// <summary>
        /// <see cref="LoadAll"/> が済んだか。**プラグインが 0 個でも true。**
        /// スクリプトの土台を組む順番の確認に使う (Phase 10b)。
        /// </summary>
        public static bool Loaded { get; private set; }

        public static void LoadAll()
        {
            if (Loaded) return;
            Loaded = true;

            string root = DirectoryPath;
            if (!Directory.Exists(root)) return;

            foreach (string folder in Directory.GetDirectories(root))
            {
                try
                {
                    Load(folder);
                }
                catch (Exception ex)
                {
                    // ここに来るのは想定外の失敗だけ。Load の中で見えている
                    // 失敗は Fail() を通って理由が付いている。
                    Fail(folder, Path.GetFileName(folder), ex.GetType().Name + ": " + ex.Message);
                }
            }

            Console.WriteLine("プラグイン: {0} 個読み込み、{1} 個失敗", loaded.Count, failures.Count);
            foreach (var f in failures)
                Console.WriteLine("  読み込めません [{0}]: {1}", f.Name, f.Reason);
        }

        static void Load(string folder)
        {
            string name = Path.GetFileName(folder);
            string manifestPath = Path.Combine(folder, "plugin.json");

            if (!File.Exists(manifestPath))
            {
                Fail(folder, name, "plugin.json がありません。");
                return;
            }

            PluginManifest manifest;
            try
            {
                manifest = JsonSerializer.Deserialize<PluginManifest>(
                    File.ReadAllText(manifestPath), ManifestOptions);
            }
            catch (JsonException ex)
            {
                Fail(folder, name, "plugin.json を読めません: " + ex.Message);
                return;
            }

            if (manifest == null)
            {
                Fail(folder, name, "plugin.json が空です。");
                return;
            }

            if (string.IsNullOrWhiteSpace(manifest.Name)) manifest.Name = name;

            // **版の照合は dll に触る前。** 読み込んだ dll は外せないので、
            // 合わないと分かっているものを読み込んではいけない。
            if (manifest.ApiVersion != PluginApi.Version)
            {
                Fail(folder, manifest.Name, string.Format(
                    "API の版が合いません (プラグイン {0} / 本体 {1})。"
                    + " プラグインの作り直しか、本体の更新が要ります。",
                    manifest.ApiVersion, PluginApi.Version));
                return;
            }

            if (string.IsNullOrWhiteSpace(manifest.Assembly))
            {
                Fail(folder, manifest.Name, "plugin.json に Assembly がありません。");
                return;
            }

            string dll = Path.Combine(folder, manifest.Assembly);
            if (!File.Exists(dll))
            {
                Fail(folder, manifest.Name, "dll がありません: " + manifest.Assembly);
                return;
            }

            Assembly assembly;
            try
            {
                assembly = new PluginAssemblyContext(dll, manifest.Name).LoadFromAssemblyPath(dll);
            }
            catch (Exception ex)
            {
                Fail(folder, manifest.Name, "dll を読めません: " + ex.Message);
                return;
            }

            // **同じアセンブリ名を 2 つ架けさせない。**
            // 橋は「名前を訊かれたら実体を返す」ものなので、同名が 2 つあると
            // どちらが返るかが読み込み順で決まる。しかも何も言わずに決まるので、
            // スクリプトが意図しない方のプラグインを掴む
            // (10a の検証で実際に起きた。同じ dll を 2 つのフォルダに置いた)。
            string assemblyName = assembly.GetName().Name;
            if (bridged.TryGetValue(assemblyName, out string owner))
            {
                Fail(folder, manifest.Name, string.Format(
                    "アセンブリ名 {0} は既に {1} が使っています。"
                    + " 同じ名前の dll を 2 つ読み込むと、スクリプトからどちらが見えるか"
                    + "決まらなくなるので読み込みません。",
                    assemblyName, owner));
                return;
            }

            // 架けるのは、入口の型を引くより前。
            // 型を引く時点で依存の解決が走ることがある。
            PluginAssemblyContext.Bridge(assembly);
            bridged[assemblyName] = manifest.Name;

            Type entry = FindEntryType(assembly, manifest, folder);
            if (entry == null) return;   // 理由は FindEntryType が入れている

            ICrkPlugin instance;
            try
            {
                instance = (ICrkPlugin)Activator.CreateInstance(entry);
            }
            catch (Exception ex)
            {
                Fail(folder, manifest.Name,
                    "入口の型を作れません (" + entry.FullName + "): " + Unwrap(ex).Message);
                return;
            }

            var plugin = new LoadedPlugin(manifest, instance, assembly, folder);

            try
            {
                instance.Initialize(plugin);
            }
            catch (Exception ex)
            {
                // **Initialize で落ちたものは読み込まなかった扱いにする。**
                // 半端に生きているプラグインが一番たちが悪い。
                Fail(folder, manifest.Name, "Initialize で失敗しました: " + Unwrap(ex).Message);
                foreach (var contract in plugin.Services.Keys.ToList()) Unregister(contract);
                return;
            }

            loaded.Add(plugin);
            Console.WriteLine("プラグインを読み込みました: {0} ({1}) 版 {2}",
                plugin.DisplayName, manifest.Name, manifest.Version ?? "?");
        }

        static Type FindEntryType(Assembly assembly, PluginManifest manifest, string folder)
        {
            if (!string.IsNullOrWhiteSpace(manifest.EntryType))
            {
                var named = assembly.GetType(manifest.EntryType, throwOnError: false);
                if (named == null)
                {
                    Fail(folder, manifest.Name, "EntryType が見つかりません: " + manifest.EntryType);
                    return null;
                }
                if (!typeof(ICrkPlugin).IsAssignableFrom(named))
                {
                    Fail(folder, manifest.Name,
                        "EntryType が ICrkPlugin を実装していません: " + manifest.EntryType);
                    return null;
                }
                return named;
            }

            // EntryType が書かれていなければ探す。
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                // **これが一番よく出る失敗。** 依存 dll をフォルダに入れ忘れると
                // ここに来る。「型を読めません」だけでは何を入れ忘れたか分からないので、
                // 中の理由を並べる。
                string why = string.Join(" / ", ex.LoaderExceptions
                    .Where(e => e != null).Select(e => e.Message).Distinct().Take(3));
                Fail(folder, manifest.Name,
                    "型を読めません (依存 dll の入れ忘れ?): " + why);
                return null;
            }

            var found = types.Where(t =>
                typeof(ICrkPlugin).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract).ToList();

            if (found.Count == 0)
            {
                Fail(folder, manifest.Name, "ICrkPlugin を実装した型がありません。");
                return null;
            }
            if (found.Count > 1)
            {
                // どれを使うか本体が決めない。作った人に決めてもらう。
                Fail(folder, manifest.Name, string.Format(
                    "ICrkPlugin を実装した型が {0} 個あります。plugin.json の EntryType で"
                    + " どれかを指定してください ({1})。",
                    found.Count, string.Join(", ", found.Select(t => t.FullName))));
                return null;
            }

            return found[0];
        }

        static void Unregister(Type contract)
        {
            services.Remove(contract);
            owners.Remove(contract);
        }

        /// <summary>
        /// <c>Activator</c> と <c>Initialize</c> の失敗は
        /// <c>TargetInvocationException</c> に包まれて来ることがある。
        /// 包みの方を出しても何も分からないので、中身を取り出す。
        /// </summary>
        static Exception Unwrap(Exception ex) => ex.InnerException ?? ex;

        static void Fail(string folder, string name, string reason) =>
            failures.Add(new PluginFailure(folder, name, reason));

        /// <summary>
        /// アプリを閉じるときに呼ぶ。**1 つが落ちても残りは呼ぶ。**
        /// </summary>
        public static void ShutdownAll()
        {
            foreach (var plugin in loaded)
            {
                try
                {
                    plugin.Instance.Shutdown();
                }
                catch (Exception ex)
                {
                    Console.WriteLine("プラグインの終了処理で失敗しました [{0}]: {1}",
                        plugin.Name, ex.Message);
                }
            }
        }
    }
}
