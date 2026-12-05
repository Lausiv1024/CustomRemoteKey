using Plugin.BLE;

namespace Phone.Ble;

/// <summary>
/// Bluetooth がオフのときに、OS が許している方法で利用者へ有効化を促す。
/// アプリが利用者の同意なしに Bluetooth をオンにすることはしない。
/// </summary>
internal static class BluetoothPowerPrompt
{
    public static bool IsOn => CrossBluetoothLE.Current.IsOn;

    /// <summary>
    /// Bluetooth が既にオンなら true。Android では OS の有効化確認を開始できた場合も
    /// true を返す (結果は既存の再接続処理が検出する)。案内できなければ false。
    /// </summary>
    public static async Task<bool> EnsureRequestedAsync(Page page)
    {
        var bluetooth = CrossBluetoothLE.Current;
        if (!bluetooth.IsAvailable)
        {
            await page.DisplayAlertAsync("Bluetoothを利用できません",
                "この端末はBluetooth Low Energyに対応していません。", "OK");
            return false;
        }

        if (bluetooth.IsOn) return true;

#if ANDROID
        // Android 12 以降では ACTION_REQUEST_ENABLE 自体にも
        // BLUETOOTH_CONNECT 権限が必要。先に通常の BLE 権限を得る。
        if (!await BlePermissions.RequestAsync())
        {
            await page.DisplayAlertAsync("Bluetoothの権限が必要です",
                "BluetoothをオンにしてPCへ接続するには、付近のデバイスへのアクセスを許可してください。", "OK");
            return false;
        }

        var activity = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity;
        if (activity is null)
        {
            await page.DisplayAlertAsync("Bluetoothがオフです",
                "端末の設定からBluetoothをオンにしてください。", "OK");
            return false;
        }

        try
        {
            // アプリ内で独自スイッチを装うのではなく、Android 標準の確認画面を使う。
            // 利用者が許可すると、この画面を離れずに Bluetooth がオンになる。
            var intent = new Android.Content.Intent(Android.Bluetooth.BluetoothAdapter.ActionRequestEnable);
            activity.StartActivity(intent);
            return true;
        }
        catch (Exception)
        {
            await page.DisplayAlertAsync("Bluetoothがオフです",
                "端末の設定からBluetoothをオンにしてください。", "OK");
            return false;
        }
#else
        // iOS はアプリから Bluetooth の有効化画面を出したり、オンにしたりできない。
        await page.DisplayAlertAsync("Bluetoothがオフです",
            "コントロールセンターまたは端末の設定からBluetoothをオンにしてください。", "OK");
        return false;
#endif
    }
}
