using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace CustomRemoteKey
{
    internal class WinAPI
    {
        private const int KEYEVENTF_EXTENDKEY = 1;
        private const int KEYEVENTF_KEYUP = 2;
        private const int KEYEVENTF_SCANCODE = 8;

        /// <summary>
        /// wScan を仮想キーではなく **Unicode のコードユニット**として扱わせる。
        /// これで送るとキーボードの配列に依らず、その文字がそのまま入る。
        /// </summary>
        private const int KEYEVENTF_UNICODE = 4;

        private const int VkReturn = 0x0D;

        private const int MAPVK_VK_TO_VSC = 0;

        [DllImport("user32.dll")]
        public static extern uint keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        [DllImport("user32.dll")]
        public static extern void SendInput(int uInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll", EntryPoint = "MapVirtualKeyA")]
        public extern static int MapVirtualKey(int wCode, int wMapType);

        [DllImport("user32.dll")]
        public extern static bool BlockInput(bool fBlockIt);

        [DllImport("user32.dll")]
        public extern static short GetKeyState(int nVirtKey);

        public static void KeyDown(int key)
        {
            KeyOperation(key, true);
        }

        public static void KeyDown(int key, bool extended)
        {
            KeyOperation(key, true, extended);
        }

        public static void KeyUp(int key) => KeyOperation(key, false);

        public static void KeyUp(int key, bool extended) => KeyOperation(key, false, extended);

        public static void KeyOperation(int key, bool keyState, bool extended = false)
        {
            INPUT[] inputs = new INPUT[1];
            int vsc = MapVirtualKey(key, MAPVK_VK_TO_VSC);
            inputs[0] = new INPUT();
            inputs[0].type = 1;
            inputs[0].ui.keyboard.wVk = (short)key;
            inputs[0].ui.keyboard.wScan = (short)vsc;
            inputs[0].ui.keyboard.dwFlags = (keyState ? 0 : KEYEVENTF_KEYUP)
                | (extended ? KEYEVENTF_EXTENDKEY : 0);
            inputs[0].ui.keyboard.time = 0;
            inputs[0].ui.keyboard.dwExtraInfo = IntPtr.Zero;
            SendInput(inputs.Length, inputs, Marshal.SizeOf(inputs[0]));
        }

        private const int INPUT_MOUSE = 0;
        private const int MOUSEEVENTF_WHEEL = 0x0800;

        /// <summary>ホイール 1 ノッチ分。Windows が決めている単位 (WHEEL_DELTA)。</summary>
        public const int WheelDelta = 120;

        /// <summary>
        /// マウスホイールを回す。<paramref name="notches"/> は正で奥 (上スクロール)。
        /// カーソルの位置はそのままで、その下にあるウィンドウが受け取る。
        /// </summary>
        public static void MouseWheel(int notches)
        {
            if (notches == 0) return;

            INPUT[] inputs = new INPUT[1];
            inputs[0] = new INPUT();
            inputs[0].type = INPUT_MOUSE;
            inputs[0].ui.mouse.mouseData = notches * WheelDelta;
            inputs[0].ui.mouse.dwFlags = MOUSEEVENTF_WHEEL;
            inputs[0].ui.mouse.dwExtraInfo = IntPtr.Zero;
            SendInput(inputs.Length, inputs, Marshal.SizeOf(inputs[0]));
        }

        /// <summary>
        /// 文字列をキー入力として流す (Phase 7)。
        ///
        /// **仮想キーコードに変換しない。** 変換するとキーボードレイアウトに
        /// 依存し、日本語や記号が別の文字になる。Unicode のコードユニットを
        /// そのまま載せれば配列に依らない。
        ///
        /// - **サロゲートペアは 2 つ続けて送る。** 文字を分解せずそのまま
        ///   流せば Windows が組み立ててくれる (絵文字が化けない)。
        /// - **改行だけは Enter に置き換える。** Unicode の 0x0A を送っても
        ///   多くのアプリで改行にならない。
        /// - CR は捨てる。CRLF が Enter 2 回にならないように。
        /// </summary>
        public static void SendText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;

            var inputs = new List<INPUT>(text.Length * 2);
            foreach (char c in text)
            {
                if (c == '\r') continue;

                if (c == '\n')
                {
                    inputs.Add(KeyInput(VkReturn, '\0', false));
                    inputs.Add(KeyInput(VkReturn, '\0', true));
                    continue;
                }

                inputs.Add(KeyInput(0, c, false));
                inputs.Add(KeyInput(0, c, true));
            }

            if (inputs.Count == 0) return;

            var array = inputs.ToArray();
            SendInput(array.Length, array, Marshal.SizeOf(array[0]));
        }

        /// <summary>
        /// キー入力 1 つぶんを組み立てる。
        /// <paramref name="vk"/> が 0 なら Unicode 入力として扱う。
        /// </summary>
        static INPUT KeyInput(int vk, char unicode, bool up)
        {
            var input = new INPUT { type = 1 };
            input.ui.keyboard.wVk = (short)vk;
            input.ui.keyboard.wScan = vk == 0 ? (short)unicode : (short)MapVirtualKey(vk, MAPVK_VK_TO_VSC);
            input.ui.keyboard.dwFlags =
                (vk == 0 ? KEYEVENTF_UNICODE : 0) | (up ? KEYEVENTF_KEYUP : 0);
            input.ui.keyboard.time = 0;
            input.ui.keyboard.dwExtraInfo = IntPtr.Zero;
            return input;
        }

        public static void SendInputKeyPress(int key)
        {
            INPUT[] inputs = new INPUT[2];

            int vsc = MapVirtualKey(key, MAPVK_VK_TO_VSC);

            inputs[0] = new INPUT();
            inputs[0].type = 1;
            inputs[0].ui.keyboard.wVk = (short)key;
            inputs[0].ui.keyboard.wScan = (short)vsc;
            inputs[0].ui.keyboard.dwFlags = 0;
            inputs[0].ui.keyboard.time = 2000;
            inputs[0].ui.keyboard.dwExtraInfo = IntPtr.Zero;

            inputs[1] = new INPUT();
            inputs[1].type = 1;
            inputs[1].ui.keyboard.wVk = (short)key;
            inputs[1].ui.keyboard.wScan = (short)vsc;
            inputs[1].ui.keyboard.dwFlags = KEYEVENTF_KEYUP;
            inputs[1].ui.keyboard.time = 0;
            inputs[1].ui.keyboard.dwExtraInfo = IntPtr.Zero;

            SendInput(inputs.Length, inputs, Marshal.SizeOf(inputs[0]));
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Win32Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public int mouseData;
        public int dwFlags;
        public int Time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT
    {
        public short wVk;
        public short wScan;
        public int dwFlags;
        public int time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HARDWAREINPUT {
        public int uMsg;
        public short wParamL;
        public short wParamH;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct INPUT_UNION
    {
        [FieldOffset(0)] public MOUSEINPUT mouse;
        [FieldOffset(0)] public KEYBDINPUT keyboard;
        [FieldOffset(0)] public HARDWAREINPUT hardware;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT
    {
        public int type;
        public INPUT_UNION ui;
    }
}
