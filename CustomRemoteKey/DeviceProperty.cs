using CustomRemoteKey.Behaviours;
using System;

namespace CustomRemoteKey
{
    public class DeviceProperty
    {
        //TODO Phase 4: Behaviours/ButtonName の固定長配列 [6,20] をやめ、
        //              プロファイルごとに { cols, rows, buttons[] } を持つ可変長モデルへ置き換える。
        //              それまでの単一の情報源としてここに定数を置く。
        public const int ProfileCount = 6;
        public const int DefaultCols = 4;
        public const int DefaultRows = 5;
        public const int ButtonsPerProfile = DefaultCols * DefaultRows;

        public Guid Id { get; set; }
        public string Name { get; set; }

        public BehaviourBase[,] Behaviours;

        public string[,] ButtonName;

        public DeviceProperty()
        {
            Behaviours = new BehaviourBase[ProfileCount, ButtonsPerProfile];
            ButtonName = new string[ProfileCount, ButtonsPerProfile];
        }
    }
}
