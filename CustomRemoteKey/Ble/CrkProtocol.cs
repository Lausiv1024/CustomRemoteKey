using System;

namespace CustomRemoteKey.Ble
{
    /// <summary>
    /// Goal.md で定義した BLE プロトコルの定数。
    /// スマホ側 (Phone/Ble/CrkProtocol.cs) と揃える必要がある。
    /// </summary>
    internal static class CrkProtocol
    {
        public static readonly Guid ServiceUuid = new Guid("074a67bf-6c46-4d99-b802-6f5e15bceaba");
        public static readonly Guid AuthUuid = new Guid("0985bbbe-c3de-4951-af0f-15fb45a83fc4");
        public static readonly Guid ControlUuid = new Guid("abd9d14b-2cd2-40d6-b6b0-aab888f87564");
        public static readonly Guid StateUuid = new Guid("efb7067d-ae62-4585-a95d-4df358b5510a");
        public static readonly Guid InfoUuid = new Guid("49f804bc-a591-4948-b0c5-803fa120a807");

        // Control opcode (Central -> Peripheral)
        public const byte OpButton = 0x01;
        public const byte OpProfile = 0x02;
        public const byte OpAnalog = 0x03;

        // State opcode (Peripheral -> Central)
        public const byte OpLayoutBegin = 0x10;
        public const byte OpButtonLabel = 0x11;
        public const byte OpLayoutEnd = 0x12;
        public const byte OpProfileChanged = 0x13;
        public const byte OpError = 0x14;

        public const int ProtocolVersion = 1;
    }
}
