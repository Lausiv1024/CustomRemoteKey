namespace Phone.Ble;

/// <summary>
/// Goal.md で定義した BLE プロトコルの定数。
/// PC 側 (Peripheral) と揃える必要がある。
/// </summary>
internal static class CrkProtocol
{
    public static readonly Guid ServiceUuid = new("074a67bf-6c46-4d99-b802-6f5e15bceaba");
    public static readonly Guid AuthUuid = new("0985bbbe-c3de-4951-af0f-15fb45a83fc4");
    public static readonly Guid ControlUuid = new("abd9d14b-2cd2-40d6-b6b0-aab888f87564");
    public static readonly Guid StateUuid = new("efb7067d-ae62-4585-a95d-4df358b5510a");
    public static readonly Guid InfoUuid = new("49f804bc-a591-4948-b0c5-803fa120a807");

    /// <summary>要求する MTU。既定の 23 では State のラベル送信に足りない。</summary>
    public const int DesiredMtu = 247;

    // Control opcode (Central -> Peripheral)
    public const byte OpButton = 0x01;
    public const byte OpProfile = 0x02;
    public const byte OpAnalog = 0x03;

    /// <summary>レイアウトの再送要求。接続直後に送る。</summary>
    public const byte OpRequestLayout = 0x05;

    // State opcode (Peripheral -> Central)
    public const byte OpLayoutBegin = 0x10;
    public const byte OpButtonLabel = 0x11;
    public const byte OpLayoutEnd = 0x12;
    public const byte OpProfileChanged = 0x13;
    public const byte OpError = 0x14;

    /// <summary>Control は 4 バイト固定長。opcode, profile, buttonId, state。</summary>
    public static byte[] ButtonEvent(int profile, int buttonId, bool pressed) =>
        [OpButton, (byte)profile, (byte)buttonId, pressed ? (byte)1 : (byte)0];

    public static byte[] RequestLayout() => [OpRequestLayout, 0, 0, 0];

    public static byte[] ProfileChange(int profile) =>
        [OpProfile, (byte)profile, 0, 0];
}
