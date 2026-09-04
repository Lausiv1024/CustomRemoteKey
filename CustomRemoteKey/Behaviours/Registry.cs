using CustomRemoteKey.Behaviours.Views;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace CustomRemoteKey.Behaviours
{
    /// <summary>
    /// Behaviour の種別レジストリ。
    /// 設定UIのモード選択はこの一覧から組み立てるので、
    /// 新しい Behaviour を足すときはここに1行追加すれば UI にも出る。
    /// </summary>
    public sealed class BehaviourEntry
    {
        public string Kind { get; }
        public string DisplayName { get; }
        public Func<ButtonBehaviour> Create { get; }
        public Func<ButtonBehaviour, IBehaviourView> CreateView { get; }

        public BehaviourEntry(string kind, string displayName,
            Func<ButtonBehaviour> create, Func<ButtonBehaviour, IBehaviourView> createView)
        {
            Kind = kind;
            DisplayName = displayName;
            Create = create;
            CreateView = createView;
        }
    }

    /// <summary>
    /// スライダーに割り当てられる動作 1 種類ぶん (Phase 6e)。
    ///
    /// ボタン側と分けてあるのは、**呼ばれ方が違う**ため
    /// (OnPressed/OnReleased と OnAbsolute/OnDelta)。
    /// 今のところ設定する項目が無いので、ボタン側と違って View は持たない。
    /// パラメータを持つ動作を足すときに <c>CreateView</c> を生やす。
    /// </summary>
    public sealed class SliderBehaviourEntry
    {
        public string Kind { get; }
        public string DisplayName { get; }
        public Func<SliderBehaviour> Create { get; }

        /// <summary>
        /// この動作が本来向いているスライダーの種類。
        /// 設定 UI で食い違いを知らせるために持つ (禁止はしない)。
        /// </summary>
        public Model.SliderMode PreferredMode { get; }

        public SliderBehaviourEntry(string kind, string displayName,
            Func<SliderBehaviour> create, Model.SliderMode preferredMode)
        {
            Kind = kind;
            DisplayName = displayName;
            Create = create;
            PreferredMode = preferredMode;
        }
    }

    public static class BehaviourRegistry
    {
        static readonly List<BehaviourEntry> entries = new List<BehaviourEntry>
        {
            new BehaviourEntry(
                HotKeyBehaviour.KindName, "ホットキー",
                () => new HotKeyBehaviour(),
                b => new HotKeyBehaviourView((HotKeyBehaviour)b)),

            new BehaviourEntry(
                PlaySoundBehaviour.KindName, "音声再生",
                () => new PlaySoundBehaviour(),
                b => new PlaySoundBehaviourView((PlaySoundBehaviour)b)),

            new BehaviourEntry(
                LaunchBehaviour.KindName, "アプリ / ファイルを開く",
                () => new LaunchBehaviour(),
                b => new LaunchBehaviourView((LaunchBehaviour)b)),

            new BehaviourEntry(
                TypeTextBehaviour.KindName, "定型文の入力",
                () => new TypeTextBehaviour(),
                b => new TypeTextBehaviourView((TypeTextBehaviour)b)),

            new BehaviourEntry(
                ScriptBehaviour.KindName, "スクリプト (C#)",
                () => new ScriptBehaviour(),
                b => new ScriptBehaviourView((ScriptBehaviour)b)),
        };

        static readonly List<SliderBehaviourEntry> sliderEntries = new List<SliderBehaviourEntry>
        {
            new SliderBehaviourEntry(
                VolumeSliderBehaviour.KindName, "音量",
                () => new VolumeSliderBehaviour(),
                Model.SliderMode.Absolute),

            new SliderBehaviourEntry(
                ScrollSliderBehaviour.KindName, "スクロール",
                () => new ScrollSliderBehaviour(),
                Model.SliderMode.Relative),
        };

        /// <summary>ボタンに割り当てられる Behaviour の一覧。UI の並び順もこれに従う。</summary>
        public static ReadOnlyCollection<BehaviourEntry> ButtonBehaviours { get; } = entries.AsReadOnly();

        /// <summary>スライダーに割り当てられる Behaviour の一覧 (Phase 6e)。</summary>
        public static ReadOnlyCollection<SliderBehaviourEntry> SliderBehaviours { get; } = sliderEntries.AsReadOnly();

        public static SliderBehaviourEntry FindSlider(string kind)
        {
            if (string.IsNullOrEmpty(kind)) return null;
            return sliderEntries.Find(e => e.Kind == kind);
        }

        /// <summary>一覧での位置。「なし」を 0 番目に置くため +1 している。</summary>
        public static int SliderIndexOf(SliderBehaviour behaviour)
        {
            if (behaviour == null) return 0;
            int index = sliderEntries.FindIndex(e => e.Kind == behaviour.Kind);
            return index < 0 ? 0 : index + 1;
        }

        public static SliderBehaviourEntry SliderFromIndex(int index)
        {
            int i = index - 1;
            return i >= 0 && i < sliderEntries.Count ? sliderEntries[i] : null;
        }

        public static BehaviourEntry Find(string kind)
        {
            if (string.IsNullOrEmpty(kind)) return null;
            return entries.Find(e => e.Kind == kind);
        }

        /// <summary>一覧での位置。「なし」を 0 番目に置くため +1 している。</summary>
        public static int IndexOf(BehaviourBase behaviour)
        {
            if (behaviour == null) return 0;
            int index = entries.FindIndex(e => e.Kind == behaviour.Kind);
            return index < 0 ? 0 : index + 1;
        }

        public static BehaviourEntry FromIndex(int index)
        {
            int i = index - 1;
            return i >= 0 && i < entries.Count ? entries[i] : null;
        }

        public static IBehaviourView CreateView(ButtonBehaviour behaviour)
        {
            if (behaviour == null) return null;
            return Find(behaviour.Kind)?.CreateView(behaviour);
        }
    }
}
