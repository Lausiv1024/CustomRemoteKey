using System.Collections.Generic;

namespace CustomRemoteKey.Native
{
    /// <summary>物理キーボードに無いキーを設定画面から選ぶための共通定義。</summary>
    public static class HotKeyCatalog
    {
        public sealed class Entry
        {
            public Entry(string name, int key, bool isExtended = false)
            {
                Name = name;
                Key = key;
                IsExtended = isExtended;
            }

            public string Name { get; }
            public int Key { get; }
            public bool IsExtended { get; }
        }

        public sealed class Group
        {
            public Group(string name, params Entry[] entries)
            {
                Name = name;
                Entries = entries;
            }

            public string Name { get; }
            public IReadOnlyList<Entry> Entries { get; }
        }

        public static IReadOnlyList<Group> Groups { get; } = new[]
        {
            new Group("ファンクションキー F1–F12", FunctionKeys(1, 12)),
            new Group("ファンクションキー F13–F24", FunctionKeys(13, 24)),
            new Group("テンキー",
                new Entry("NumPad 0", 0x60), new Entry("NumPad 1", 0x61),
                new Entry("NumPad 2", 0x62), new Entry("NumPad 3", 0x63),
                new Entry("NumPad 4", 0x64), new Entry("NumPad 5", 0x65),
                new Entry("NumPad 6", 0x66), new Entry("NumPad 7", 0x67),
                new Entry("NumPad 8", 0x68), new Entry("NumPad 9", 0x69),
                new Entry("NumPad +", 0x6B), new Entry("NumPad -", 0x6D),
                new Entry("NumPad *", 0x6A), new Entry("NumPad /", 0x6F),
                new Entry("NumPad .", 0x6E),
                // VK_RETURN は通常 Enter と同じ。拡張キーフラグでテンキー側を区別する。
                new Entry("NumPad Enter", 0x0D, true), new Entry("NumLock", 0x90)),
            new Group("メディア操作",
                new Entry("再生 / 一時停止", 0xB3), new Entry("次のトラック", 0xB0),
                new Entry("前のトラック", 0xB1), new Entry("停止", 0xB2)),
            new Group("音量",
                new Entry("ミュート", 0xAD), new Entry("音量を上げる", 0xAF),
                new Entry("音量を下げる", 0xAE)),
            new Group("その他",
                new Entry("PrintScreen", 0x2C), new Entry("Pause", 0x13),
                new Entry("ScrollLock", 0x91), new Entry("Apps", 0x5D),
                new Entry("Insert", 0x2D), new Entry("Home", 0x24),
                new Entry("End", 0x23), new Entry("PageUp", 0x21),
                new Entry("PageDown", 0x22)),
        };

        static Entry[] FunctionKeys(int first, int last)
        {
            var entries = new Entry[last - first + 1];
            for (int number = first; number <= last; number++)
                entries[number - first] = new Entry("F" + number, 0x6F + number);
            return entries;
        }

        /// <summary>押し続けたときに繰り返してよいキーか。</summary>
        public static bool IsRepeatable(int key)
        {
            // トラック操作、再生/停止、ミュートはトグル系なので 1 回だけ送る。
            return key != 0xAD && key != 0xB0 && key != 0xB1 && key != 0xB2 && key != 0xB3;
        }
    }
}
