namespace Phone.Ble.Security;

/// <summary>ペアリング済みの PC 1 台分。</summary>
internal sealed class PairedPc
{
    public Guid DeviceId { get; init; }
    public string Name { get; init; }
    public string BleAddress { get; init; }
    public byte[] PairingKey { get; init; }
}

/// <summary>
/// ペアリング結果の保存先。
///
/// 長期鍵 (PairingKey) だけは <see cref="SecureStorage"/> に置く。Android では
/// KeyStore に紐づいた暗号化領域になるので、他アプリから読めない。
/// 表示名と BLE アドレスは秘密ではないので Preferences で足りる。
///
/// TODO Phase 5e: 複数台の PC を登録できるようにする。今は 1 台だけ覚える。
/// </summary>
internal static class PairingStore
{
    const string KeyAddress = "crk.pc.address";
    const string KeyName = "crk.pc.name";
    const string KeyDeviceId = "crk.pc.deviceId";
    const string SecureKeyPrefix = "crk.pairingKey.";

    public static async Task<bool> SaveAsync(PairedPc pc)
    {
        try
        {
            await SecureStorage.Default.SetAsync(
                SecureKeyPrefix + pc.BleAddress, Convert.ToBase64String(pc.PairingKey));

            Preferences.Default.Set(KeyAddress, pc.BleAddress);
            Preferences.Default.Set(KeyName, pc.Name ?? "");
            Preferences.Default.Set(KeyDeviceId, pc.DeviceId.ToString());
            return true;
        }
        catch (Exception ex)
        {
            // 端末によっては SecureStorage が使えないことがある。
            // 鍵を平文で書くくらいなら失敗させる。
            System.Diagnostics.Debug.WriteLine($"[Pairing] 保存に失敗: {ex.Message}");
            return false;
        }
    }

    public static async Task<PairedPc> LoadAsync()
    {
        string address = Preferences.Default.Get(KeyAddress, null as string);
        if (string.IsNullOrEmpty(address)) return null;

        try
        {
            string encoded = await SecureStorage.Default.GetAsync(SecureKeyPrefix + address);
            if (string.IsNullOrEmpty(encoded)) return null;

            Guid.TryParse(Preferences.Default.Get(KeyDeviceId, ""), out var deviceId);

            return new PairedPc
            {
                DeviceId = deviceId,
                Name = Preferences.Default.Get(KeyName, ""),
                BleAddress = address,
                PairingKey = Convert.FromBase64String(encoded),
            };
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Pairing] 読み込みに失敗: {ex.Message}");
            return null;
        }
    }

    public static void Clear()
    {
        string address = Preferences.Default.Get(KeyAddress, null as string);
        if (!string.IsNullOrEmpty(address))
            SecureStorage.Default.Remove(SecureKeyPrefix + address);

        Preferences.Default.Remove(KeyAddress);
        Preferences.Default.Remove(KeyName);
        Preferences.Default.Remove(KeyDeviceId);
    }
}
