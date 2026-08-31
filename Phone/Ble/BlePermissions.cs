namespace Phone.Ble;

/// <summary>
/// BLE の実行時権限。Android 12 (API 31) で要求される権限が変わったため分岐が要る。
///   - API 31 以降 : BLUETOOTH_SCAN / BLUETOOTH_CONNECT
///   - API 30 以下 : BLUETOOTH / BLUETOOTH_ADMIN + 位置情報
/// マニフェストの BLUETOOTH_SCAN には neverForLocation を付けているので、
/// API 31 以降で位置情報は要求されない。
/// </summary>
internal static class BlePermissions
{
    public static async Task<bool> RequestAsync()
    {
        var status = await Permissions.CheckStatusAsync<Permissions.Bluetooth>();
        if (status != PermissionStatus.Granted)
            status = await Permissions.RequestAsync<Permissions.Bluetooth>();

        if (status != PermissionStatus.Granted)
            return false;

#if ANDROID
        // API 30 以下ではスキャンに位置情報権限が必要
        if (!OperatingSystem.IsAndroidVersionAtLeast(31))
        {
            var location = await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>();
            if (location != PermissionStatus.Granted)
                location = await Permissions.RequestAsync<Permissions.LocationWhenInUse>();

            if (location != PermissionStatus.Granted)
                return false;
        }
#endif

        return true;
    }
}
