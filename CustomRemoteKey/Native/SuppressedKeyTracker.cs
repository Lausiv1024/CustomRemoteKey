using System.Collections.Generic;
using System.Linq;

namespace CustomRemoteKey.Native
{
    /// <summary>フックで捨てた KeyDown と、後から届く KeyUp を対応付ける。</summary>
    public sealed class SuppressedKeyTracker
    {
        readonly HashSet<int> keys = new HashSet<int>();

        public void Add(int keyCode) => keys.Add(keyCode);

        public bool RemoveKeyUp(int keyCode)
        {
            if (keys.Remove(keyCode)) return true;

            int family = ModifierFamily(keyCode);
            if (family == 0) return false;

            // フックが Down を generic VK_CONTROL、Up を VK_LCONTROL のように
            // 左右付きコードで返す場合にも、同じ修飾キー同士なら対応させる。
            int match = keys.FirstOrDefault(key => ModifierFamily(key) == family);
            return match != 0 && keys.Remove(match);
        }

        static int ModifierFamily(int keyCode)
        {
            if (keyCode == 0x10 || keyCode == 0xA0 || keyCode == 0xA1) return 1;
            if (keyCode == 0x11 || keyCode == 0xA2 || keyCode == 0xA3) return 2;
            if (keyCode == 0x12 || keyCode == 0xA4 || keyCode == 0xA5) return 3;
            if (keyCode == 0x5B || keyCode == 0x5C) return 4;
            return 0;
        }
    }
}
