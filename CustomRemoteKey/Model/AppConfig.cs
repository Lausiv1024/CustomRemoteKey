using CustomRemoteKey.Behaviours;
using System;
using System.Collections.Generic;

namespace CustomRemoteKey.Model
{
    /// <summary>設定ファイルのルート。</summary>
    public sealed class AppConfig
    {
        /// <summary>スキーマのバージョン。将来の移行判定に使う。</summary>
        public int Version { get; set; } = 1;

        public List<DeviceConfig> Devices { get; set; } = new List<DeviceConfig>();
    }

    /// <summary>
    /// ペアリング済みのスマホ 1 台分。プロファイルはデバイスごとに持つ
    /// (端末によって画面サイズが違うため、グリッドサイズを変えられるようにする)。
    /// </summary>
    public sealed class DeviceConfig
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = "";
        public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;

        // Phase 5b のペアリングで埋まる。BleAddress はスキャンを不要にするため、
        // PairingKey (Base64) は Phase 5c のセッション鍵の導出元として使う。
        // 未ペアリングのデバイスでは両方 null。
        public string BleAddress { get; set; }
        public string PairingKey { get; set; }

        public List<ProfileConfig> Profiles { get; set; } = new List<ProfileConfig>();

        public static DeviceConfig CreateDefault(string name)
        {
            var device = new DeviceConfig { Name = name };
            for (int i = 0; i < DefaultLayout.ProfileCount; i++)
                device.Profiles.Add(ProfileConfig.CreateDefault());
            return device;
        }

        /// <summary>プロファイル数が足りない設定ファイルを読んだときに補う。</summary>
        public void EnsureProfiles()
        {
            Profiles ??= new List<ProfileConfig>();
            while (Profiles.Count < DefaultLayout.ProfileCount)
                Profiles.Add(ProfileConfig.CreateDefault());
            foreach (var profile in Profiles)
                profile.EnsureSize();
        }
    }

    /// <summary>プロファイル 1 面。グリッドサイズは面ごとに変えられる。</summary>
    public sealed class ProfileConfig
    {
        public int Cols { get; set; } = DefaultLayout.Cols;
        public int Rows { get; set; } = DefaultLayout.Rows;

        public List<ButtonConfig> Buttons { get; set; } = new List<ButtonConfig>();

        //TODO Phase 6: 本数可変。動作の実装もそこで行う。
        public List<SliderConfig> Sliders { get; set; } = new List<SliderConfig>();

        public int ButtonCount => Cols * Rows;

        public static ProfileConfig CreateDefault()
        {
            var profile = new ProfileConfig();
            profile.EnsureSize();
            return profile;
        }

        /// <summary>
        /// Buttons の要素数を Cols*Rows に合わせる。グリッド変更時にも使う。
        ///
        /// **グリッドサイズの範囲を守るのはここ (PC が唯一の情報源)。**
        /// BLE 上の buttonId は row*cols+col なので、スマホ側で列数を丸めると
        /// 対応がずれて別のボタンが発火する。丸めるなら送り出す前にやる。
        /// </summary>
        public void EnsureSize()
        {
            Buttons ??= new List<ButtonConfig>();
            Sliders ??= new List<SliderConfig>();

            Cols = Math.Clamp(Cols, DefaultLayout.MinCols, DefaultLayout.MaxCols);
            Rows = Math.Clamp(Rows, DefaultLayout.MinRows, DefaultLayout.MaxRows);

            while (Buttons.Count < ButtonCount) Buttons.Add(new ButtonConfig());
            if (Buttons.Count > ButtonCount) Buttons.RemoveRange(ButtonCount, Buttons.Count - ButtonCount);
        }

        public ButtonConfig ButtonAt(int index) =>
            index >= 0 && index < Buttons.Count ? Buttons[index] : null;
    }

    public sealed class ButtonConfig
    {
        public string Label { get; set; } = "";
        public ButtonBehaviour Behaviour { get; set; }
    }

    public enum SliderMode
    {
        /// <summary>ツマミの位置がそのまま値。音量バーのような使い方。</summary>
        Absolute = 0,

        /// <summary>動かした分を差分として送る。離すと中央に戻る。</summary>
        Relative = 1,
    }

    public sealed class SliderConfig
    {
        public string Label { get; set; } = "";
        public SliderMode Mode { get; set; } = SliderMode.Absolute;
        public SliderBehaviour Behaviour { get; set; }
    }

    /// <summary>既定のレイアウト。定数の単一の情報源。</summary>
    public static class DefaultLayout
    {
        public const int ProfileCount = 6;
        public const int Cols = 4;
        public const int Rows = 5;

        // グリッドサイズの範囲 (Goal.md「Phase 6 の仕様」)。
        // 上限はスマホの画面幅で押せる大きさの目安で、6b で実機を触って詰める。
        public const int MinCols = 1;
        public const int MaxCols = 6;
        public const int MinRows = 1;
        public const int MaxRows = 8;
    }
}
