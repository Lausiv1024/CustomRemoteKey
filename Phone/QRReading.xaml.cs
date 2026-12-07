using CommunityToolkit.Maui.Alerts;
using CommunityToolkit.Maui.Core;
using Phone.Ble;
using Phone.Ble.Security;
using ZXing.Net.Maui;

namespace Phone;

/// <summary>
/// アプリ層ペアリングのスマホ側 UI (Goal.md「初回ペアリング」)。
///
/// QR は中間者攻撃を防ぐための帯域外チャネルとして使う。QR には PC の
/// エフェメラル ECDH 公開鍵と BLE アドレスが入っている。
/// </summary>
public partial class QRReading : ContentPage
{
    // 読み取りからペアリング完了までの間、次の QR を拾わないようにする。
    // BarcodesDetected はカメラのスレッドから連続で飛んでくる。
    bool _handling;

    public QRReading()
    {
        InitializeComponent();

        // ペアリング QR は 100 文字を超えてそれなりに密なので、
        // 形式を QR だけに絞ったうえで TryHarder を立てておく。
        Reader.Options = new BarcodeReaderOptions
        {
            Formats = BarcodeFormat.QrCode,
            AutoRotate = true,
            TryHarder = true,
            Multiple = false,
        };
    }

    private void Reader_BarcodesDetected(object sender, BarcodeDetectionEventArgs e)
    {
        string value = e.Results?.FirstOrDefault()?.Value;
        if (string.IsNullOrEmpty(value)) return;

        // カメラのスレッドで来る。UI に触る前に必ず本スレッドへ移す。
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            if (_handling) return;
            _handling = true;
            Reader.IsDetecting = false;

            Console.WriteLine("Scanned Data : {0}", value);
            await RunPairingAsync(value);
        });
    }

    async Task RunPairingAsync(string qrText)
    {
        Processing.IsRunning = true;
        try
        {
            if (!PairingQr.TryParse(qrText, out var pcFingerprint, out var bleAddress, out var parseError))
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

            // ペアリング前なので、まだ認証できる材料が無い。未認証で繋ぐ。
            Status.Text = $"PC に接続しています ({PairingQr.ToDisplay(bleAddress)})...";
            if (!await ble.ConnectAsync(null, bleAddress))
            {
                await FailAsync("PC に接続できませんでした。PC 側でアプリが起動しているか確認してください。");
                return;
            }

            Status.Text = "鍵を交換しています...";
            var result = await ble.PairAsync(pcFingerprint, DeviceInfo.Current.Model);
            if (!result.Success)
            {
                await ble.DisconnectAsync();
                await FailAsync(result.Error);
                return;
            }

            // スマホから見た中間者は QR のハッシュ照合で排除できている。PC から見て
            // 「繋いできたのがこのスマホか」を確かめられるのはこのコードだけなので、必ず確認させる。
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
                PairingVersion = PairedPc.HybridPairingVersion,
            };

            if (!await PairingStore.SaveAsync(paired))
            {
                await ble.DisconnectAsync();
                await FailAsync("ペアリング情報を安全に保存できませんでした。");
                return;
            }

            // 今の接続はまだ未認証なので、このままだと PC はボタンを捨てる。
            // 繋ぎ直させずに、その場でセッションを張ってしまう。
            Processing.IsRunning = true;
            Status.Text = "セッションを確立しています...";
            await ble.EstablishSessionAsync(paired);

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

    /// <summary>失敗を伝えて読み取りに戻す。読み直せば何度でもやり直せる。</summary>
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

        _handling = false;
        Reader.IsDetecting = true;
    }

    private async Task MakeToast(string message)
    {
        var toast = Toast.Make(message, ToastDuration.Short, 14);
        CancellationTokenSource src = new();
        await toast.Show(src.Token);
    }

    private void ContentPage_Appearing(object sender, EventArgs e)
    {
        _handling = false;
        Status.Text = "";
        Reader.IsDetecting = true;
    }

    /// <summary>
    /// ページを離れるときは必ず検出とライトを止める。
    /// カメラを掴んだまま離れると、カメラのコールバックが破棄済みの
    /// エグゼキュータに積まれてプロセスごと落ちる。
    /// </summary>
    private void ContentPage_Disappearing(object sender, EventArgs e)
    {
        Reader.IsDetecting = false;
        Reader.IsTorchOn = false;
    }

    private void Torch_Toggled(object sender, ToggledEventArgs e)
    {
        Reader.IsTorchOn = Torch.IsToggled;
    }
}
