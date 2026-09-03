using System;
using System.Text.Json.Serialization;

namespace CustomRemoteKey.Behaviours
{
    /// <summary>
    /// マウスホイールを回す (Phase 6e)。
    ///
    /// 相対値スライダー向け。ジョグダイヤルを倒している間だけ、
    /// 倒した量に比例した速さでスクロールし続ける。
    /// カーソルは動かさないので、**カーソルの下にあるウィンドウ**が受け取る。
    /// </summary>
    public sealed class ScrollSliderBehaviour : SliderBehaviour
    {
        public const string KindName = "scroll";

        [JsonIgnore]
        public override string Kind => KindName;

        /// <summary>
        /// 1 ノッチ出すのに必要な差分の積算量。
        ///
        /// Goal.md には当初「delta にノッチ (120) を掛ける」と書いていたが、
        /// **これは 6c で delta の範囲を ±100・最大 30回/秒 と決める前の
        /// 見積もりで、そのままでは毎秒 3000 ノッチになって使い物にならない。**
        ///
        /// 目一杯倒したときに毎秒 20 ノッチ (Windows の既定 3 行 × 20 = 60行/秒)
        /// になるようにする:
        ///   100 (最大 delta) × 30 (回/秒) ÷ 150 = 20 ノッチ/秒
        /// 半分まで倒せば半分の速さになり、倒し具合と速さが素直に比例する。
        /// </summary>
        const int UnitsPerNotch = 150;

        /// <summary>
        /// ノッチに満たない端数。
        ///
        /// **持ち越さないと遅い操作が完全に無視される。** 例えば delta=10 は
        /// 1 回では 1 ノッチに届かないので、貯めておいて 15 回目で 1 ノッチ出す。
        ///
        /// 設定に残す意味は無いので保存しない。
        /// </summary>
        [JsonIgnore]
        int accumulated;

        public override void OnDelta(sbyte delta)
        {
            // スマホの「上に倒す」= 上へスクロール。ホイールは正が奥 (上) なので
            // そのまま渡してよい。
            WinAPI.MouseWheel(Accumulate(delta));
        }

        /// <summary>
        /// 差分を積算して、今回出すべきノッチ数を返す。
        ///
        /// **副作用を持たせていないのは検算のため。** 実際にホイールを回すと
        /// 画面が動いてしまい、何ノッチ出たのかを確かめられない。
        /// </summary>
        public int Accumulate(sbyte delta)
        {
            if (delta == 0)
            {
                // 中央に戻ったら端数を捨てる。持ち越すと、次に逆へ倒したときに
                // 前と逆向きの 1 ノッチが混ざる。
                accumulated = 0;
                return 0;
            }

            // 向きが変わったら端数を持ち越さない (上と同じ理由)。
            if (Math.Sign(delta) != Math.Sign(accumulated)) accumulated = 0;

            accumulated += delta;

            int notches = accumulated / UnitsPerNotch;
            accumulated -= notches * UnitsPerNotch;
            return notches;
        }

        /// <summary>
        /// 絶対値スライダーに割り当てられたとき。
        ///
        /// **何もしない。** ツマミの絶対位置とスクロール量には対応が無く、
        /// 「位置 128 = どこまでスクロール」を決めようが無い。
        /// 設定 UI で選べてしまうのは避けられないので、ここで黙って落とす。
        /// </summary>
        public override void OnAbsolute(byte value)
        {
        }
    }
}
