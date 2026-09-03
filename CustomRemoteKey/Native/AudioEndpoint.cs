using System;
using System.Runtime.InteropServices;

namespace CustomRemoteKey.Native
{
    /// <summary>
    /// 既定の再生デバイスのマスター音量を読み書きする (Phase 6e)。
    ///
    /// Core Audio (MMDevice) の COM を直接叩く。NAudio などを入れれば早いが、
    /// 使うのが「既定デバイスの音量を読む/書く」の 2 つだけなので、
    /// 依存を増やさずに必要な分だけ宣言している。
    ///
    /// **既定デバイスは実行中に変わりうる** (ヘッドホンを挿す、Bluetooth
    /// スピーカーが繋がる)。そのとき古い <c>IAudioEndpointVolume</c> は
    /// エラーを返すようになるので、失敗したら捨てて取り直す。
    ///
    /// 呼び出しはすべて UI スレッドから行う前提 (MainWindow の Dispatcher)。
    /// COM のアパートメントをまたがせないため、ここでスレッドを増やさない。
    /// </summary>
    internal static class AudioEndpoint
    {
        // eRender (再生) / eMultimedia (マルチメディア用途の既定)
        const int DataFlowRender = 0;
        const int RoleMultimedia = 1;

        static IAudioEndpointVolume _volume;

        /// <summary>
        /// 音量変更の発行元を示す GUID。今は誰も見ていないが、引数として要る。
        /// 将来 <c>IAudioEndpointVolumeCallback</c> を使うなら、
        /// **自分が出した変更を自分で拾い直さない**ための目印になる。
        /// </summary>
        static Guid _eventContext = Guid.NewGuid();

        /// <summary>
        /// 現在のマスター音量 (0.0〜1.0)。取れなければ null。
        /// </summary>
        public static float? GetMasterVolume()
        {
            var volume = Acquire();
            if (volume == null) return null;

            try
            {
                float level;
                if (volume.GetMasterVolumeLevelScalar(out level) != 0) { Drop(); return null; }
                return level;
            }
            catch (Exception)
            {
                // 既定デバイスが差し替わると RPC_E_DISCONNECTED などが飛ぶ。
                Drop();
                return null;
            }
        }

        /// <summary>
        /// マスター音量を設定する (0.0〜1.0)。成否を返す。
        /// </summary>
        public static bool SetMasterVolume(float level)
        {
            if (level < 0f) level = 0f;
            if (level > 1f) level = 1f;

            var volume = Acquire();
            if (volume == null) return false;

            try
            {
                if (volume.SetMasterVolumeLevelScalar(level, ref _eventContext) != 0) { Drop(); return false; }
                return true;
            }
            catch (Exception)
            {
                Drop();
                return false;
            }
        }

        static IAudioEndpointVolume Acquire()
        {
            if (_volume != null) return _volume;

            try
            {
                var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();

                IMMDevice device;
                if (enumerator.GetDefaultAudioEndpoint(DataFlowRender, RoleMultimedia, out device) != 0)
                    return null;
                if (device == null) return null;

                var iid = typeof(IAudioEndpointVolume).GUID;
                object raw;
                if (device.Activate(ref iid, /* CLSCTX_ALL */ 23, IntPtr.Zero, out raw) != 0)
                    return null;

                _volume = raw as IAudioEndpointVolume;
                return _volume;
            }
            catch (Exception)
            {
                // 音声デバイスが 1 つも無い環境ではここに来る。
                _volume = null;
                return null;
            }
        }

        /// <summary>取り直しのために手放す。次の呼び出しで作り直される。</summary>
        static void Drop()
        {
            var volume = _volume;
            _volume = null;
            if (volume == null) return;
            try { Marshal.ReleaseComObject(volume); } catch { }
        }

        // ------------------------------------------------------------------
        // COM の宣言
        //
        // **メソッドの並び順が vtable の順序そのもの。** 使わないものでも、
        // 手前にあるなら宣言を削ってはいけない。順番がずれると別の関数を呼ぶ。
        // 逆に、末尾の使わないものは省いてよい (呼ばなければ届かないため)。
        // ------------------------------------------------------------------

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class MMDeviceEnumerator
        {
        }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);

            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig]
            int Activate(ref Guid iid, int clsCtx, IntPtr activationParams,
                         [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
            [PreserveSig] int GetChannelCount(out int channelCount);
            [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid eventContext);
            [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid eventContext);
            [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        }
    }
}
