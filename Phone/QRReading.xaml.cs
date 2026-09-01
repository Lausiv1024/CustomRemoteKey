using CommunityToolkit.Maui.Alerts;
using CommunityToolkit.Maui.Core;
using Phone.Ble;
using Phone.Ble.Security;

namespace Phone;

/// <summary>
/// アプリ層ペアリングのスマホ側 UI (Goal.md「初回ペアリング」)。
///
/// QR は中間者攻撃を防ぐための帯域外チャネルとして使う。QR には PC の
/// エフェメラル ECDH 公開鍵と BLE アドレスが入っている。
/// </summary>
public partial class QRReading : ContentPage
{
    bool scanned = false;

    public QRReading()
    {
        InitializeComponent();
    }

    private void Camera_CamerasLoaded(object sender, EventArgs e)
    {
        if (Camera.Cameras.Count > 0)
        {
            Camera.Camera = Camera.Cameras.First();
            MainThread.BeginInvokeOnMainThread(async () =>
            {
                await Task.Delay(500);
                await Camera.StopCameraAsync();
                await Camera.StartCameraAsync();
            });
        }
    }

    private async void Camera_BarcodeDetected(object sender, Camera.MAUI.ZXingHelper.BarcodeEventArgs args)
    {
        if (scanned) return;
        scanned = true;
        string scannedText = args.Result[0].Text;
        Console.WriteLine("Scanned Data : {0}", scannedText);
        await Camera.StopCameraAsync();
        Camera.BarCodeDetectionEnabled = false;

        if (DebugMode.IsToggled)
        {
            MainThread.BeginInvokeOnMainThread(async () =>
            {
                await MakeToast(scannedText);
                await Task.Delay(1000);
                await ResumeScanningAsync();
            });
            if (scannedText.IndexOf("http://") == 0 || scannedText.IndexOf("https://") == 0)
            {
                Uri uri = new(scannedText);
                await Browser.Default.OpenAsync(uri, BrowserLaunchMode.SystemPreferred);
            }
            return;
        }

        MainThread.BeginInvokeOnMainThread(async () => await RunPairingAsync(scannedText));
    }

    async Task RunPairingAsync(string qrText)
    {
        Processing.IsRunning = true;
        try
        {
            if (!PairingQr.TryParse(qrText, out var pcPublicKey, out var bleAddress, out var parseError))
            {
                await FailAsync(parseError);
                return;
            }

            var ble = MainPage.Instance?.Ble;
            if (ble is null)
            {
                await FailAsync("BLE が初期化されていません。アプリを起動し直してください。");
                return;
            }

            if (!await BlePermissions.RequestAsync())
            {
                await FailAsync("BLE の権限が許可されませんでした。");
                return;
            }

            Status.Text = $"PC に接続しています ({PairingQr.ToDisplay(bleAddress)})...";
            if (!await ble.ConnectAsync(bleAddress))
            {
                await FailAsync("PC に接続できませんでした。PC 側でアプリが起動しているか確認してください。");
                return;
            }

            Status.Text = "ペアリング要求を送信しています...";
            var result = await ble.PairAsync(pcPublicKey, DeviceInfo.Current.Model);
            if (!result.Success)
            {
                await ble.DisconnectAsync();
                await FailAsync(result.Error);
                return;
            }

            // ここが中間者への最後の砦。QR を読ませている時点で本来は排除できているが、
            // QR を使わない経路を将来足すことも考えて常に確認させる。
            Processing.IsRunning = false;
            Status.Text = "";
            bool matched = await DisplayAlertAsync(
                "確認コード",
                $"PC の画面に出ている6桁のコードと一致していますか？\n\n{result.ConfirmCode}",
                "一致する", "一致しない");

            if (!matched)
            {
                await ble.DisconnectAsync();
                await FailAsync("コードが一致しないため中止しました。もう一度やり直してください。");
                return;
            }

            var paired = new PairedPc
            {
                DeviceId = result.DeviceId,
                Name = ble.PcName ?? "PC",
                BleAddress = bleAddress,
                PairingKey = result.PairingKey,
            };

            if (!await PairingStore.SaveAsync(paired))
            {
                await ble.DisconnectAsync();
                await FailAsync("ペアリング情報を安全に保存できませんでした。");
                return;
            }

            await MakeToast("ペアリングが完了しました。");
            await Navigation.PopAsync();
        }
        catch (Exception ex)
        {
            await FailAsync($"ペアリングに失敗しました: {ex.Message}");
        }
        finally
        {
            Processing.IsRunning = false;
        }
    }

    /// <summary>失敗を伝えてスキャンに戻す。読み直せば何度でもやり直せる。</summary>
    async Task FailAsync(string message)
    {
        Processing.IsRunning = false;
        Status.Text = message;

        // ここで例外を漏らすと呼び出し元の catch が再び FailAsync を呼びかねないので、
        // 失敗の通知だけは何があっても投げない。
        try
        {
            await MakeToast(message);
        }
        catch (Exception ex)
        {
            Console.WriteLine("トーストの表示に失敗: {0}", ex.Message);
        }

        await ResumeScanningAsync();
    }

    async Task ResumeScanningAsync()
    {
        try
        {
            scanned = false;
            Camera.BarCodeDetectionEnabled = true;
            await Camera.StartCameraAsync();
        }
        catch (Exception ex)
        {
            // ページを離れる途中などでカメラを開き直せないことがある
            Console.WriteLine("カメラの再開に失敗: {0}", ex.Message);
        }
    }

    private async Task MakeToast(string message)
    {
        var toast = Toast.Make(message, ToastDuration.Short, 14);
        CancellationTokenSource src = new();
        await toast.Show(src.Token);
    }

    private void ContentPage_Disappearing(object sender, EventArgs e)
    {
        Camera.TorchEnabled = false;
    }

    private void Torch_Toggled(object sender, ToggledEventArgs e)
    {
        Camera.TorchEnabled = Torch.IsToggled;
    }
}
