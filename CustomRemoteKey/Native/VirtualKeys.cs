using System;
using System.Collections.Generic;

namespace CustomRemoteKey.Native
{
    /// <summary>
    /// 仮想キーコードと名前の相互変換 (Phase 9a)。
    ///
    /// <para><b>これを自前で持つ理由。</b>元は
    /// <c>System.Windows.Forms.KeysConverter</c> を使っていたが、
    /// そのために <c>UseWindowsForms</c> を立てる必要があり、
    /// **たった 1 か所の表示のために WinForms を丸ごと抱えていた**。
    /// Avalonia 移行 (Phase 9) では持ち越せないので、表にして持つ。</para>
    ///
    /// <para>スクリプトの <c>crk.Key("ctrl+shift+s")</c> の読み取りも、
    /// ホットキーの表示もここを通る。**片方だけ直して食い違うことがない。**</para>
    ///
    /// <para>ここは UI フレームワークに依存しない。Win32 の仮想キーコードは
    /// OS が決めた値なので、WPF でも Avalonia でも同じ。</para>
    /// </summary>
    public static class VirtualKeys
    {
        /// <summary>
        /// 表示に使う名前。**1 つのキーに 1 つだけ**
        /// (読み取りの別名は <see cref="Aliases"/> に置く)。
        /// </summary>
        static readonly Dictionary<int, string> Names = new Dictionary<int, string>
        {
            { 0x08, "Backspace" }, { 0x09, "Tab" },
            { 0x0D, "Enter" }, { 0x13, "Pause" },
            { 0x14, "CapsLock" }, { 0x1B, "Esc" },
            { 0x20, "Space" }, { 0x21, "PageUp" }, { 0x22, "PageDown" },
            { 0x23, "End" }, { 0x24, "Home" },
            { 0x25, "Left" }, { 0x26, "Up" }, { 0x27, "Right" }, { 0x28, "Down" },
            { 0x2C, "PrintScreen" }, { 0x2D, "Insert" }, { 0x2E, "Delete" },

            // 修飾キー。左右を区別しない側 (0xA0 未満) も来ることがある。
            { 0x10, "Shift" }, { 0x11, "Control" }, { 0x12, "Alt" },
            { 0xA0, "Shift" }, { 0xA1, "Shift" },
            { 0xA2, "Control" }, { 0xA3, "Control" },
            { 0xA4, "Alt" }, { 0xA5, "Alt" },
            { 0x5B, "Win" }, { 0x5C, "Win" }, { 0x5D, "Apps" },

            { 0x6A, "NumPad*" }, { 0x6B, "NumPad+" },
            { 0x6D, "NumPad-" }, { 0x6E, "NumPad." }, { 0x6F, "NumPad/" },
            { 0x90, "NumLock" }, { 0x91, "ScrollLock" },

            // OEM。**日本語配列を基準にした表記**にしてある
            // (英語配列だと一部ずれるが、記号の位置は配列で変わるので
            //  どちらかに寄せるしかない)。
            { 0xBA, ":" }, { 0xBB, ";" }, { 0xBC, "," }, { 0xBD, "-" },
            { 0xBE, "." }, { 0xBF, "/" }, { 0xC0, "@" },
            { 0xDB, "[" }, { 0xDC, "\\" }, { 0xDD, "]" }, { 0xDE, "^" },
            { 0xE2, "_" },

            { 0xAD, "Mute" }, { 0xAE, "VolumeDown" }, { 0xAF, "VolumeUp" },
            { 0xB0, "NextTrack" }, { 0xB1, "PrevTrack" },
            { 0xB2, "StopMedia" }, { 0xB3, "PlayPause" },
        };

        /// <summary>
        /// 読み取りだけで使う別名。<c>crk.Key("ctrl+s")</c> のように
        /// **人が打つ側の揺れ**を吸収する。
        /// </summary>
        static readonly Dictionary<string, int> Aliases =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            // **修飾キーは左固定のコードに寄せる。** Names には
            // 左右を区別しない 0x10/0x11/0x12 も入っていて、そのままだと
            // 先に見つかったそちらが選ばれる。SendInput に流すのは
            // Phase 7 以来ずっと左のコードなので、揃えておく。
            { "shift", 0xA0 }, { "control", 0xA2 }, { "ctrl", 0xA2 }, { "alt", 0xA4 },

            { "escape", 0x1B },
            { "return", 0x0D },
            { "back", 0x08 },
            { "del", 0x2E },
            { "windows", 0x5B }, { "meta", 0x5B },

            // **"menu" は Alt。** Win32 の VK_MENU が Alt なので、
            // これを右クリックキー (VK_APPS = "Apps") に振ると
            // 既に書かれたスクリプトの意味が変わる。
            { "menu", 0xA4 },
            { "pgup", 0x21 }, { "pgdn", 0x22 },
        };

        /// <summary>名前 → 仮想キーコード。読めなければ 0。</summary>
        static readonly Dictionary<string, int> ByName = BuildByName();

        static Dictionary<string, int> BuildByName()
        {
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            // 表示名から引けるようにする。**左右のある修飾キーは左を採る**
            // (Names には 0xA0/0xA1 の両方が "Shift" で入っているため、
            //  後から来た右で上書きさせない)。
            foreach (var pair in Names)
                if (!map.ContainsKey(pair.Value)) map[pair.Value] = pair.Key;

            foreach (var pair in Aliases) map[pair.Key] = pair.Value;
            return map;
        }

        /// <summary>
        /// 表示用の名前。分からなければ <c>Key(0x??)</c> の形で返す。
        /// **空文字を返さない。** 「未設定」と「名前が分からない」を
        /// 見分けられなくなるため。
        /// </summary>
        public static string Name(int vk)
        {
            if (vk >= 'A' && vk <= 'Z') return ((char)vk).ToString();
            if (vk >= '0' && vk <= '9') return ((char)vk).ToString();

            if (vk >= 0x60 && vk <= 0x69) return "NumPad" + (vk - 0x60);
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F);

            string name;
            if (Names.TryGetValue(vk, out name)) return name;

            return string.Format("Key(0x{0:X2})", vk);
        }

        /// <summary>
        /// 名前 → 仮想キーコード。読めなければ 0。
        /// </summary>
        public static int Parse(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return 0;
            string part = name.Trim();

            int known;
            if (ByName.TryGetValue(part, out known)) return known;

            if (part.Length == 1)
            {
                char c = char.ToUpperInvariant(part[0]);
                if (c >= 'A' && c <= 'Z') return c;
                if (c >= '0' && c <= '9') return c;
            }

            // F1〜F24。"F" だけ、"F0"、"F25" は弾く。
            if (part.Length >= 2 && (part[0] == 'F' || part[0] == 'f'))
            {
                int n;
                if (int.TryParse(part.Substring(1), out n) && n >= 1 && n <= 24)
                    return 0x6F + n;
            }

            return 0;
        }

        /// <summary>
        /// <c>"ctrl+shift+s"</c> を押す順の仮想キーコードに直す。
        /// **1 つでも読めなければ空を返す。** 半端に押すと
        /// 意図しないキーが OS に流れる。
        /// </summary>
        public static List<int> ParseCombo(string combo)
        {
            var result = new List<int>();
            if (string.IsNullOrWhiteSpace(combo)) return result;

            foreach (string raw in combo.Split('+'))
            {
                string part = raw.Trim();
                if (part.Length == 0) continue;

                int vk = Parse(part);
                if (vk == 0) return new List<int>();
                result.Add(vk);
            }
            return result;
        }
    }
}
