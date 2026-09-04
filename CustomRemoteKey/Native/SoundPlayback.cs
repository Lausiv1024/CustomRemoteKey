using System;
using System.IO;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace CustomRemoteKey.Native
{
    /// <summary>
    /// 音声ファイルを 1 つ鳴らす (Phase 7)。
    ///
    /// **WinRT の <see cref="MediaPlayer"/> を使う。**
    /// WPF の <c>System.Windows.Media.MediaPlayer</c> ではない。
    /// あちらは PresentationCore にあり、Behaviour 層から触ると
    /// Phase 8 の Avalonia 移行を塞ぐ。WinRT の方は UI フレームワークと
    /// 無関係なのでそのまま持っていける (BLE で既に WinRT を使っている)。
    ///
    /// 元は <c>System.Media.SoundPlayer</c> だったが、あれは WAV 専用で
    /// 手元にある mp3 が鳴らなかった。こちらなら mp3 / wav / wma / m4a が鳴る
    /// (非パッケージの WPF アプリでも動くことを実機で確認済み)。
    ///
    /// **生成は最初に鳴らすときまで遅らせる。** ボタンは最大 600 個
    /// (6 面 × 10×10) 置けるので、割り当てただけで音声のグラフを
    /// 抱えるのは無駄。
    /// </summary>
    internal sealed class SoundPlayback : IDisposable
    {
        MediaPlayer _player;

        /// <summary>今 <see cref="_player"/> に読ませてあるファイル。</summary>
        string _openPath;

        /// <summary>
        /// 鳴らす。**連打しても重ねず、頭から鳴らし直す。**
        /// </summary>
        /// <param name="path">音声ファイル。</param>
        /// <param name="volumePercent">0〜100。範囲外は丸める。</param>
        public void Play(string path, int volumePercent)
        {
            if (string.IsNullOrWhiteSpace(path)) return;

            if (!File.Exists(path))
            {
                // 黙って何も起きないと「ボタンが効かない」に見える。
                Console.WriteLine("音声ファイルが見つかりません: {0}", path);
                return;
            }

            try
            {
                if (_player == null)
                {
                    _player = new MediaPlayer();
                    _player.MediaFailed += (sender, args) =>
                        Console.WriteLine("音声の再生に失敗: {0} ({1})", _openPath, args.Error);
                }

                _player.Volume = Math.Clamp(volumePercent, 0, 100) / 100.0;

                if (!string.Equals(_openPath, path, StringComparison.OrdinalIgnoreCase))
                {
                    _player.Source = MediaSource.CreateFromUri(new Uri(path));
                    _openPath = path;
                }
                else
                {
                    // 同じ音をもう一度。読み直さずに頭へ戻す。
                    // まだ開き終わっていないと投げるので、そのときは
                    // 下の Play に任せる (どのみち頭から始まる)。
                    try { _player.PlaybackSession.Position = TimeSpan.Zero; }
                    catch { }
                }

                _player.Play();

                // 鳴らしたことをログに残す。**音が出ない**という相談のときに、
                // 「呼ばれていない」のか「呼ばれたが鳴らない」のかが分かれる。
                Console.WriteLine("音声を再生: {0} (音量 {1}%)",
                    Path.GetFileName(path), Math.Clamp(volumePercent, 0, 100));
            }
            catch (Exception ex)
            {
                Console.WriteLine("音声の再生に失敗: {0} ({1})", path, ex.Message);
            }
        }

        /// <summary>鳴っていれば止める。設定画面の試聴を止めるのに使う。</summary>
        public void Stop()
        {
            try
            {
                if (_player == null) return;
                _player.Pause();
                _player.PlaybackSession.Position = TimeSpan.Zero;
            }
            catch (Exception ex)
            {
                Console.WriteLine("音声の停止に失敗: {0}", ex.Message);
            }
        }

        public void Dispose()
        {
            try { _player?.Dispose(); }
            catch { }
            _player = null;
            _openPath = null;
        }
    }
}
