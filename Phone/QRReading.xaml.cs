using CommunityToolkit.Maui.Alerts;
using CommunityToolkit.Maui.Core;

namespace Phone;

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
                scanned = false;
                Camera.BarCodeDetectionEnabled = true;
                await Camera.StartCameraAsync();
            });
            if (scannedText.IndexOf("http://") == 0 || scannedText.IndexOf("https://") == 0)
            {
                Uri uri = new(scannedText);
                await Browser.Default.OpenAsync(uri, BrowserLaunchMode.SystemPreferred);
            }
            return;
        }

        //TODO Phase 5: ここでアプリ層ペアリングを行う。
        //   1. QR から PC のエフェメラル ECDH 公開鍵を取り出す
        //   2. 自分の ECDH 鍵ペアを生成し、Auth Characteristic へ公開鍵を書き込む
        //   3. 共有秘密から PairingKey を導出し SecureStorage へ保存する
        //   4. 6桁の確認コードを表示してユーザーに一致を確認させる
        // 旧実装 (IP一覧の解析 + RSA で AES 鍵を暗号化 + TCP 接続) は Phase 0 で削除済み。
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            await MakeToast("ペアリングは未実装です (Phase 5)");
            await Navigation.PopAsync();
        });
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
