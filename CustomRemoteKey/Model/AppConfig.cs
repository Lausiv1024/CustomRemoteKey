using CustomRemoteKey.Behaviours;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace CustomRemoteKey.Model
{
    /// <summary>設定ファイルのルート。</summary>
    public sealed class AppConfig
    {
        /// <summary>
        /// 今のスキーマのバージョン。
        ///   1: Buttons が行優先のフラットな配列 (添字 = row*cols+col)
        ///   2: Buttons が座標 (Col, Row) を持つ。空のボタンは保存しない (Phase 6b)
        /// </summary>
        public const int CurrentVersion = 2;

        /// <summary>スキーマのバージョン。移行の判定に使う。</summary>
        public int Version { get; set; } = CurrentVersion;

        public List<DeviceConfig> Devices { get; set; } = new List<DeviceConfig>();

        /// <summary>
        /// プラグインの設定 (Phase 10c)。外側の鍵は <c>plugin.json</c> の
        /// <c>Name</c>、内側はプラグインが出した項目の <c>Key</c>。
        ///
        /// <para><b>値は文字列だけで持つ。</b>型を持たせると、プラグインが
        /// 項目の種類を変えたときに読めなくなる。解釈はプラグインの側の仕事。</para>
        ///
        /// <para><b>プラグインを外しても消さない。</b>入れ直したときに
        /// 設定し直させないため。捨てるのはユーザーが決めること。</para>
        /// </summary>
        public Dictionary<string, Dictionary<string, string>> Plugins { get; set; }
            = new Dictionary<string, Dictionary<string, string>>();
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

        /// <summary>
        /// PairingKey をどの方式のペアリングで作ったか。
        /// 0 (欄が無い古い設定) = ECDH だけ (v1)、2 = ECDH + ML-KEM-768 のハイブリッド。
        ///
        /// v1 の鍵もセッション確立には使えるが、ペアリング時の通信を録られていれば
        /// 量子計算機で解かれうる。区別しておいて再ペアリングを勧めるためにある。
        /// </summary>
        public int PairingVersion { get; set; }

        /// <summary>耐量子のハイブリッド方式でペアリングしたときの <see cref="PairingVersion"/>。</summary>
        public const int HybridPairingVersion = 2;

        /// <summary>
        /// 大きいグリッドを許可する (Phase 6b、UI 上は「タブレットモード」)。
        ///
        /// 画面の広さは端末の性質なのでプロファイルごとではなくデバイスごとに持つ。
        /// 有効にすると上限が 8×8 から 10×10 に上がる。
        /// </summary>
        public bool LargeGrid { get; set; }

        [JsonIgnore]
        public int MaxCols => LargeGrid ? DefaultLayout.LargeMaxCols : DefaultLayout.MaxCols;

        [JsonIgnore]
        public int MaxRows => LargeGrid ? DefaultLayout.LargeMaxRows : DefaultLayout.MaxRows;

        /// <summary>
        /// このデバイスが今出している面 (Phase 6d)。実行時だけの状態なので保存しない。
        ///
        /// 6c までは PC が 1 つだけ持っていたので、**片方のスマホが面を切り替えると
        /// もう片方の扱いまで変わっていた**。接続ごとに持たせて切り離す。
        ///
        /// 保存しないのは、次に繋いだときにどの面を出すかを決めるのはスマホ側で、
        /// PC が覚えていると食い違うため。繋ぎ直せばスマホが 0x02 で教えてくる。
        /// </summary>
        [JsonIgnore]
        public int ActiveProfile { get; set; }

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
            for (int i = 0; i < Profiles.Count; i++)
            {
                Profiles[i] ??= ProfileConfig.CreateDefault();
                Profiles[i].EnsureSize(MaxCols, MaxRows);
            }
        }
    }

    /// <summary>プロファイル 1 面。グリッドサイズは面ごとに変えられる。</summary>
    public sealed class ProfileConfig
    {
        public int Cols { get; set; } = DefaultLayout.Cols;
        public int Rows { get; set; } = DefaultLayout.Rows;

        /// <summary>
        /// 割り当て済みのボタン。**座標 (Col, Row) で引く**。
        ///
        /// 添字ではなく座標で持つのは、列数を変えても割り当てが横にずれないため。
        /// **グリッドの外に出たボタンもここに残す。** 縮めた分は画面から消えるだけで、
        /// 広げ直せば戻ってくる (誤って縮めても失われない)。
        /// 空のボタンは保存しない (隠れたボタンが溜まって設定ファイルが太るため)。
        /// </summary>
        public List<ButtonConfig> Buttons { get; set; } = new List<ButtonConfig>();

        /// <summary>
        /// 画面に出すスライダーの本数 (0〜<see cref="DefaultLayout.MaxSliders"/>)。
        ///
        /// <see cref="Sliders"/> の要素数とは分けてある。ボタンと同じ考え方で、
        /// **本数を減らしても定義は消さない**。増やし直せば戻ってくる。
        /// </summary>
        public int SliderCount { get; set; }

        /// <summary>
        /// スライダーの定義。添字が sliderId。本数を減らしても消さないので、
        /// 常に <see cref="DefaultLayout.MaxSliders"/> 個ある
        /// (上限が 2 本なので、ボタンのように空を捨てる必要はない)。
        /// </summary>
        public List<SliderConfig> Sliders { get; set; } = new List<SliderConfig>();

        [JsonIgnore]
        public int ButtonCount => Cols * Rows;

        public static ProfileConfig CreateDefault()
        {
            var profile = new ProfileConfig();
            profile.EnsureSize(DefaultLayout.MaxCols, DefaultLayout.MaxRows);
            return profile;
        }

        /// <summary>
        /// グリッドサイズを範囲に収め、空のボタンを捨てる。
        ///
        /// **グリッドサイズの範囲を守るのはここ (PC が唯一の情報源)。**
        /// BLE 上の buttonId は row*cols+col なので、スマホ側で列数を丸めると
        /// 対応がずれて別のボタンが発火する。丸めるなら送り出す前にやる。
        ///
        /// **はみ出したボタンは消さない。** 縮めても割り当てを失わないため。
        /// </summary>
        public void EnsureSize(int maxCols, int maxRows)
        {
            Buttons ??= new List<ButtonConfig>();
            Sliders ??= new List<SliderConfig>();

            Cols = Math.Clamp(Cols, DefaultLayout.MinCols, maxCols);
            Rows = Math.Clamp(Rows, DefaultLayout.MinRows, maxRows);

            Buttons.RemoveAll(b => b == null || b.IsEmpty);

            // スライダーは上限 2 本と少ないので、常に枠を確保しておく。
            // 本数を減らしても定義が残るのはボタンと同じ考え方。
            SliderCount = Math.Clamp(SliderCount, 0, DefaultLayout.MaxSliders);
            while (Sliders.Count < DefaultLayout.MaxSliders) Sliders.Add(new SliderConfig());
            for (int i = 0; i < Sliders.Count; i++) Sliders[i] ??= new SliderConfig();
            if (Sliders.Count > DefaultLayout.MaxSliders)
                Sliders.RemoveRange(DefaultLayout.MaxSliders, Sliders.Count - DefaultLayout.MaxSliders);
        }

        /// <summary>
        /// 今のグリッドでの buttonId から割り当てを引く。未割り当てなら null。
        /// </summary>
        public ButtonConfig Find(int buttonId)
        {
            if (buttonId < 0 || buttonId >= ButtonCount) return null;
            return FindAt(buttonId % Cols, buttonId / Cols);
        }

        /// <summary>今の本数の範囲でスライダーの定義を引く。範囲外なら null。</summary>
        public SliderConfig SliderAt(int sliderId) =>
            sliderId >= 0 && sliderId < SliderCount && sliderId < Sliders.Count
                ? Sliders[sliderId]
                : null;

        public ButtonConfig FindAt(int col, int row) =>
            Buttons?.FirstOrDefault(b => b != null && b.Col == col && b.Row == row);

        /// <summary>
        /// 編集用に引く。未割り当てなら作って登録する。
        /// 中身が空のまま残ったものは次の <see cref="EnsureSize"/> で捨てられる。
        /// </summary>
        public ButtonConfig GetOrCreate(int buttonId)
        {
            if (buttonId < 0 || buttonId >= ButtonCount) return null;

            var existing = Find(buttonId);
            if (existing != null) return existing;

            var created = new ButtonConfig
            {
                Col = buttonId % Cols,
                Row = buttonId / Cols,
            };
            Buttons.Add(created);
            return created;
        }

        /// <summary>
        /// v1 (添字 = row*cols+col) の並びに座標を振る (Phase 6b の移行)。
        /// **Cols を丸める前に呼ぶこと。** 保存時の列数で振らないと座標がずれる。
        /// </summary>
        public void MigrateFromV1()
        {
            Buttons ??= new List<ButtonConfig>();

            int cols = Math.Max(Cols, 1);
            for (int i = 0; i < Buttons.Count; i++)
            {
                if (Buttons[i] == null) continue;
                Buttons[i].Col = i % cols;
                Buttons[i].Row = i / cols;
            }
        }
    }

    public sealed class ButtonConfig
    {
        /// <summary>グリッド上の位置 (Phase 6b)。列数を変えても割り当てがずれないよう座標で持つ。</summary>
        public int Col { get; set; }
        public int Row { get; set; }

        public string Label { get; set; } = "";
        public ButtonBehaviour Behaviour { get; set; }

        /// <summary>ラベルも動作も無いなら保存する意味が無い。</summary>
        [JsonIgnore]
        public bool IsEmpty => string.IsNullOrEmpty(Label) && Behaviour == null;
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
        public const int MinCols = 1;
        public const int MinRows = 1;

        /// <summary>通常の上限。これ以上はスマホの画面幅で押せなくなる。</summary>
        public const int MaxCols = 8;
        public const int MaxRows = 8;

        /// <summary>LargeGrid (タブレットモード) を有効にしたときの上限。</summary>
        public const int LargeMaxCols = 10;
        public const int LargeMaxRows = 10;

        /// <summary>1プロファイルに置けるスライダーの本数の上限 (Phase 6c)。</summary>
        public const int MaxSliders = 2;

        /// <summary>
        /// プロトコル上の天井。buttonId が 1 バイトなので、これ以上は表現できない。
        /// 上の上限はすべてこの内側に収まっている (10×10 = 100)。
        /// </summary>
        public const int MaxButtons = 256;
    }
}
