using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace CustomRemoteKey.Native
{
    /// <summary>
    /// スタートメニューの「すべてのアプリ」に並ぶアプリの一覧を取る。
    ///
    /// <para><b>見ているのは <c>shell:AppsFolder</c></b> (エクスプローラーの
    /// アドレス欄に打つと出る仮想フォルダ)。スタートメニューの .lnk を
    /// 自分で漁ると MS Store などの<b>パッケージアプリが漏れ</b>、WinRT の
    /// <c>PackageManager</c> だと逆に<b>普通のアプリが漏れる</b>。
    /// ここなら両方が同じ形で並ぶ。</para>
    ///
    /// <para>各項目の解析名は AppUserModelID
    /// (<c>Microsoft.WindowsCalculator_8wekyb3d8bbwe!App</c> など。
    /// 普通のアプリはパスや <c>{既知フォルダの GUID}\foo.exe</c> の形)。
    /// <b>どちらも <c>shell:AppsFolder\</c> を前に付ければ、
    /// <see cref="Behaviours.LaunchBehaviour"/> の <c>UseShellExecute</c>
    /// でそのまま開ける</b>ので、起動側には手を入れていない。
    /// パッケージアプリの exe を直接指定しても起動できないのはこのため
    /// (WindowsApps の下は直接実行できない)。</para>
    /// </summary>
    public static class StartApps
    {
        /// <summary>これを前に付けた文字列を「開くもの」に入れる。</summary>
        public const string Prefix = @"shell:AppsFolder\";

        public sealed class Entry
        {
            public Entry(string name, string appId)
            {
                Name = name;
                AppId = appId;
            }

            /// <summary>スタートメニューに出ている名前。</summary>
            public string Name { get; }

            /// <summary>AppUserModelID (またはパス)。</summary>
            public string AppId { get; }

            /// <summary>「開くもの」に入れる文字列。</summary>
            public string Target => Prefix + AppId;

            public override string ToString() => Name;
        }

        /// <summary>
        /// 一覧を取る。取れなければ空。
        ///
        /// <b>専用の STA スレッドで読む。</b>400 件ほどあると 1 秒近く
        /// かかることがあり、UI スレッドで読むと設定画面が固まる。
        /// Shell の COM は STA を前提にしているので、スレッドプールには投げない。
        /// </summary>
        public static Task<IReadOnlyList<Entry>> LoadAsync()
        {
            var done = new TaskCompletionSource<IReadOnlyList<Entry>>();

            var thread = new Thread(() =>
            {
                try
                {
                    done.SetResult(Load());
                }
                catch (Exception ex)
                {
                    Console.WriteLine("アプリ一覧を取れませんでした: {0}", ex.Message);
                    done.SetResult(Array.Empty<Entry>());
                }
            })
            {
                IsBackground = true,
                Name = "StartApps",
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();

            return done.Task;
        }

        /// <summary>
        /// <c>Shell.Application</c> を dynamic で叩く。
        /// IShellFolder などを手で宣言しても同じことができるが、
        /// 欲しいのは「名前」と「解析名」の 2 つだけなので、これで足りる。
        /// </summary>
        static IReadOnlyList<Entry> Load()
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type == null) return Array.Empty<Entry>();

            object shell = null;
            object folder = null;
            object items = null;
            var list = new List<Entry>();

            try
            {
                shell = Activator.CreateInstance(type);
                folder = ((dynamic)shell).NameSpace("shell:AppsFolder");
                if (folder == null) return Array.Empty<Entry>();

                items = ((dynamic)folder).Items();
                int count = ((dynamic)items).Count;

                for (int i = 0; i < count; i++)
                {
                    object item = null;
                    try
                    {
                        item = ((dynamic)items).Item(i);
                        if (item == null) continue;

                        string name = ((dynamic)item).Name;
                        string id = ((dynamic)item).Path;
                        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id))
                            continue;

                        list.Add(new Entry(name, id));
                    }
                    catch (Exception)
                    {
                        // 1 件読めなくても残りは出す。
                    }
                    finally
                    {
                        Release(item);
                    }
                }
            }
            finally
            {
                Release(items);
                Release(folder);
                Release(shell);
            }

            return list
                .GroupBy(e => e.AppId, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        static void Release(object com)
        {
            if (com != null && Marshal.IsComObject(com))
                Marshal.ReleaseComObject(com);
        }
    }
}
