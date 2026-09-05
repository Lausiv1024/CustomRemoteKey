using Avalonia.Controls;
using Avalonia.Platform.Storage;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace CustomRemoteKey.Ui
{
    /// <summary>
    /// ファイル選択 (Phase 9b)。<c>Microsoft.Win32.OpenFileDialog</c> の置き換え。
    ///
    /// <para><b>Avalonia のファイル選択は非同期。</b>WPF の
    /// <c>ShowDialog()</c> はその場で答えが返ったが、こちらは待つ側が
    /// async になる。設定 UI の Click ハンドラを <c>async void</c> に
    /// しているのはこのため。</para>
    ///
    /// <para>ダイアログには持ち主のウィンドウが要る。設定 UI は
    /// 本体のウィンドウの中にしか出ないので、<see cref="MainWindow.Instance"/>
    /// から取る。無ければ何もせず null を返す (選ばなかったのと同じ)。</para>
    /// </summary>
    public static class FilePicker
    {
        /// <summary>
        /// 開くファイルを選ばせる。選ばなければ null。
        /// </summary>
        public static async Task<string> OpenAsync(string title, params FilePickerFileType[] types)
        {
            var storage = Storage();
            if (storage == null) return null;

            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title,
                AllowMultiple = false,
                FileTypeFilter = types,
            });

            return files.Count == 0 ? null : PathOf(files[0]);
        }

        /// <summary>
        /// 保存先を選ばせる。選ばなければ null。
        /// </summary>
        public static async Task<string> SaveAsync(string title, string suggestedName,
                                                   string defaultExtension,
                                                   params FilePickerFileType[] types)
        {
            var storage = Storage();
            if (storage == null) return null;

            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = title,
                SuggestedFileName = suggestedName,
                DefaultExtension = defaultExtension,
                FileTypeChoices = types,
            });

            return file == null ? null : PathOf(file);
        }

        /// <summary>
        /// 選ばれたものを普通のパスに直す。
        ///
        /// <b>Avalonia は <c>file://</c> の URI で返す。</b>そのまま
        /// <c>File.ReadAllText</c> に渡すと開けない。
        /// </summary>
        static string PathOf(IStorageItem item)
        {
            try
            {
                return item.Path.IsAbsoluteUri && item.Path.IsFile
                    ? item.Path.LocalPath
                    : item.Path.ToString();
            }
            catch (Exception)
            {
                return item.Name;
            }
        }

        static IStorageProvider Storage()
        {
            var window = MainWindow.Instance;
            return window == null ? null : window.StorageProvider;
        }

        // ------------------------------------------------------------------
        // よく使う絞り込み
        // ------------------------------------------------------------------

        public static FilePickerFileType Any =>
            new FilePickerFileType("すべてのファイル") { Patterns = new List<string> { "*" } };

        public static FilePickerFileType Executables =>
            new FilePickerFileType("実行ファイル")
            { Patterns = new List<string> { "*.exe", "*.bat", "*.cmd" } };

        public static FilePickerFileType Audio =>
            new FilePickerFileType("音声ファイル")
            { Patterns = new List<string> { "*.mp3", "*.wav", "*.wma", "*.m4a", "*.aac", "*.flac" } };

        public static FilePickerFileType CSharpScript =>
            new FilePickerFileType("C# スクリプト")
            { Patterns = new List<string> { "*.csx", "*.cs" } };
    }
}
