using System;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CustomRemoteKey.Model
{
    /// <summary>
    /// 設定ファイルの読み書き。%AppData%\CustomRemoteKey\config.json。
    /// </summary>
    public static class ConfigStore
    {
        static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            // 日本語のラベルを \uXXXX にエスケープさせない (手で開いて読めるように)
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        public static string DirectoryPath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CustomRemoteKey");

        public static string FilePath => Path.Combine(DirectoryPath, "config.json");

        static string RunningMarkerPath => Path.Combine(DirectoryPath, "running.marker");

        /// <summary>
        /// 前回が正常終了だったかを調べ、実行中マーカーを置く。
        ///
        /// 強制終了されると Windows は GATT の登録を1分ほど保持し、その間
        /// スマホからはサービスが見えるのに応答が返らない状態になる。
        /// 死んだプロセスからは後始末できないので、次回起動時に警告するしかない。
        /// </summary>
        public static bool MarkRunningAndCheckPreviousCrash()
        {
            try
            {
                Directory.CreateDirectory(DirectoryPath);
                bool crashed = File.Exists(RunningMarkerPath);
                File.WriteAllText(RunningMarkerPath, DateTime.Now.ToString("o"));
                return crashed;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>正常終了時にマーカーを消す。</summary>
        public static void ClearRunningMarker()
        {
            try
            {
                if (File.Exists(RunningMarkerPath)) File.Delete(RunningMarkerPath);
            }
            catch
            {
                // 消せなくても致命的ではない
            }
        }

        public static AppConfig Load()
        {
            try
            {
                if (!File.Exists(FilePath))
                {
                    Console.WriteLine("設定ファイルが無いので新規作成します: {0}", FilePath);
                    return CreateDefault();
                }

                var json = File.ReadAllText(FilePath);
                var config = JsonSerializer.Deserialize<AppConfig>(json, Options);
                if (config == null) return CreateDefault();

                config.Devices ??= new System.Collections.Generic.List<DeviceConfig>();

                // **EnsureProfiles より先に移行する。** EnsureProfiles は Cols を
                // 丸めてしまうので、保存時の列数で座標を振れなくなる。
                Migrate(config);

                foreach (var device in config.Devices)
                    device.EnsureProfiles();

                if (config.Devices.Count == 0)
                    config.Devices.Add(DeviceConfig.CreateDefault("未登録のデバイス"));

                Console.WriteLine("設定を読み込みました: {0} ({1} デバイス)", FilePath, config.Devices.Count);
                return config;
            }
            catch (Exception ex)
            {
                // 壊れた設定で起動不能になるより、退避して初期状態で立ち上げる方がまし
                Console.WriteLine("設定の読み込みに失敗: {0}", ex.Message);
                TryBackupBrokenFile();
                return CreateDefault();
            }
        }

        /// <summary>
        /// 古いスキーマを今の形に移す (Phase 6b)。
        ///
        /// v1 は Buttons が行優先のフラットな配列で、添字が row*cols+col だった。
        /// v2 では各ボタンが座標を持つので、**保存時の列数で座標を振り直す**。
        /// </summary>
        static void Migrate(AppConfig config)
        {
            if (config.Version >= AppConfig.CurrentVersion) return;

            int moved = 0;
            foreach (var device in config.Devices)
            {
                if (device?.Profiles == null) continue;
                foreach (var profile in device.Profiles)
                {
                    if (profile == null) continue;
                    profile.MigrateFromV1();
                    moved += profile.Buttons?.Count ?? 0;
                }
            }

            Console.WriteLine("設定を v{0} から v{1} へ移行しました (ボタン {2} 件を座標で持つ形に変更)",
                config.Version, AppConfig.CurrentVersion, moved);
            config.Version = AppConfig.CurrentVersion;
        }

        public static void Save(AppConfig config)
        {
            try
            {
                Directory.CreateDirectory(DirectoryPath);

                // 書き込み中の電源断で設定を失わないよう、一時ファイル経由で置き換える
                var temp = FilePath + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(config, Options));

                if (File.Exists(FilePath)) File.Replace(temp, FilePath, null);
                else File.Move(temp, FilePath);
            }
            catch (Exception ex)
            {
                Console.WriteLine("設定の保存に失敗: {0}", ex.Message);
            }
        }

        static AppConfig CreateDefault()
        {
            var config = new AppConfig();
            config.Devices.Add(DeviceConfig.CreateDefault("未登録のデバイス"));
            return config;
        }

        static void TryBackupBrokenFile()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                var backup = FilePath + ".broken-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                File.Move(FilePath, backup);
                Console.WriteLine("壊れた設定を退避しました: {0}", backup);
            }
            catch
            {
                // 退避に失敗しても起動は続ける
            }
        }
    }
}
