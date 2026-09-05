using System;
using System.Collections.Generic;

namespace CustomRemoteKey.Plugins
{
    /// <summary>
    /// 設定 1 項目の種類 (Phase 10c)。
    ///
    /// **増やすときは本体の描画も足すこと。** 知らない種類が来たら
    /// 本体は文字列として扱う (描けないより、素の入力欄でも触れる方がまし)。
    /// </summary>
    public enum PluginSettingKind
    {
        /// <summary>1 行の文字列。</summary>
        Text,

        /// <summary>伏せ字にする文字列。**保存は平文**なので、そのつもりで使うこと。</summary>
        Secret,

        /// <summary>整数。</summary>
        Number,

        /// <summary>チェックボックス。</summary>
        Toggle,

        /// <summary>ファイルのパス。本体が「選ぶ...」ボタンを添える。</summary>
        File,

        /// <summary><see cref="PluginSetting.Choices"/> から選ぶ。</summary>
        Choice,
    }

    /// <summary>
    /// プラグインが出す設定項目 1 つぶん (Phase 10c)。
    ///
    /// <para><b>UI の型は出てこない。</b>これは「何を訊きたいか」の宣言で、
    /// どう描くかは本体が決める。ここに UI が入ると、本体の UI を
    /// 入れ替えるだけでプラグインが全部壊れる (Phase 9 で実際に効いた線引き)。</para>
    /// </summary>
    public sealed class PluginSetting
    {
        /// <summary>
        /// 保存の鍵。**プラグインの中で一意にすること。**
        /// 設定ファイルにこの名前で入る。
        /// </summary>
        public string Key { get; set; }

        /// <summary>設定画面に出す見出し。</summary>
        public string Label { get; set; }

        /// <summary>見出しの下に薄く出す説明。無くてよい。</summary>
        public string Description { get; set; }

        /// <summary>この項目の種類。本体はこれを見て描き方を決める。</summary>
        public PluginSettingKind Kind { get; set; }

        /// <summary>まだ何も入っていないときの値。</summary>
        public string Default { get; set; }

        /// <summary><see cref="PluginSettingKind.Choice"/> のときの選択肢。</summary>
        public IReadOnlyList<string> Choices { get; set; }
    }

    /// <summary>
    /// 設定を出し入れするプラグイン (Phase 10c)。
    ///
    /// <para><b><see cref="ICrkPlugin"/> とは別にしてある。</b>
    /// 設定の要らないプラグインに空の実装を書かせないため。
    /// 実装していなければ、本体は設定画面にそのプラグインの欄を作らない。</para>
    /// </summary>
    public interface IPluginSettings
    {
        /// <summary>
        /// 訊きたいこと。**呼ばれるたびに同じものを返すこと。**
        /// 設定画面を開くたびに呼ばれる。
        /// </summary>
        IReadOnlyList<PluginSetting> Describe();

        /// <summary>
        /// 値が変わったときに呼ばれる。起動時にも 1 度、保存済みの値で呼ばれる。
        ///
        /// <para><b>ここで重い処理をしないこと。</b>設定画面で 1 文字打つたびに
        /// 呼ばれる。繋ぎ直しなどは「次に使われたとき」に回す。</para>
        ///
        /// <para>例外を投げても本体は動き続ける。理由はログに出る。</para>
        /// </summary>
        void Apply(IReadOnlyDictionary<string, string> values);
    }
}
