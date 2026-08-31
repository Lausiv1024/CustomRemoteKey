using CustomRemoteKey.Behaviours;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace CustomRemoteKey
{
    public class DeviceProperty
    {
        public Guid Id { get; set; }
        public string Name { get; set; }

        public BehaviourBase[,] Behaviours;

        public string[,] ButtonName;

        //TODO Phase 4: Behaviours/ButtonName の固定長配列 [6,20] をやめ、
        //              プロファイルごとに { cols, rows, buttons[] } を持つ可変長モデルへ置き換える。

        public DeviceProperty()
        {
            Behaviours = new BehaviourBase[6, 20];
            ButtonName = new string[6, 20];
        }
    }
}
