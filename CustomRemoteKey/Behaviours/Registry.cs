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
        };

        /// <summary>ボタンに割り当てられる Behaviour の一覧。UI の並び順もこれに従う。</summary>
        public static ReadOnlyCollection<BehaviourEntry> ButtonBehaviours { get; } = entries.AsReadOnly();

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
