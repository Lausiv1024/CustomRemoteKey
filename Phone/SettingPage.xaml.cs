using CommunityToolkit.Maui.Alerts;
using Phone.Ble.Security;

namespace Phone;

/// <summary>
/// 設定画面。登録済みの PC を並べ、つなぐ相手を選ばせる (Phase 5e)。
/// </summary>
public partial class SettingPage : ContentPage
{
    public SettingPage()
    {
        InitializeComponent();
        DiagnosticsSwitch.IsToggled = DisplaySettings.ShowDiagnostics;
        DeviceDetails.IsVisible = DisplaySettings.ShowDiagnostics;
    }

    private void DiagnosticsSwitch_Toggled(object sender, ToggledEventArgs e)
    {
        DisplaySettings.ShowDiagnostics = e.Value;
        DeviceDetails.IsVisible = e.Value;
    }

    private async void Button_Clicked(object sender, EventArgs e)
    {
        PermissionStatus isCameraAllowed = await Permissions.CheckStatusAsync<Permissions.Camera>();
        if (isCameraAllowed != PermissionStatus.Granted)
        {
            if (isCameraAllowed == PermissionStatus.Disabled || isCameraAllowed == PermissionStatus.Unknown)
            {
                var a = Toast.Make("カメラはこのデバイスでサポートされていません．");
                await a.Show();
                return;
            }
            await DisplayAlertAsync("PCの追加", "QRの読み取りでカメラを使用します．\nこの後のダイアログでカメラの使用を許可してください．", "OK");
            PermissionStatus status = await Permissions.RequestAsync<Permissions.Camera>();

            if (status != PermissionStatus.Granted)
            {
                var a = Toast.Make("カメラを使用するには許可が必要です．");
                await a.Show();
                return;
            }
        }
        await Navigation.PushAsync(new QRReading());
    }

    /// <summary>
    /// 一覧を組み直す。ペアリングから戻ってきた直後も拾えるよう、表示のたびに読み直す。
    /// </summary>
    void BuildPcList()
    {
        PcList.Children.Clear();

        var list = PairingStore.List();
        EmptyHint.IsVisible = list.Count == 0;

        string selected = PairingStore.SelectedAddress;

        // 1 台しか無ければ選択の有無に関わらずそれを使うので、印もそれに合わせる。
        if (string.IsNullOrEmpty(selected) && list.Count == 1) selected = list[0].Address;

        foreach (var pc in list)
        {
            bool isSelected = pc.Address == selected;

            var row = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = new GridLength(24) },
                    new ColumnDefinition { Width = GridLength.Star },
                    new ColumnDefinition { Width = GridLength.Auto },
                },
                Padding = new Thickness(0, 10),
                ColumnSpacing = 8,
            };

            row.Add(new Label
            {
                Text = isSelected ? "●" : "",
                VerticalOptions = LayoutOptions.Center,
            }, 0);

            var text = new VerticalStackLayout();
            text.Add(new Label
            {
                Text = string.IsNullOrWhiteSpace(pc.Name) ? "(名前なし)" : pc.Name,
                FontSize = 16,
                FontAttributes = isSelected ? FontAttributes.Bold : FontAttributes.None,
            });
            text.Add(new Label
            {
                Text = PairingQr.ToDisplay(pc.Address),
                FontSize = 12,
                Opacity = 0.7,
            });
            if (pc.IsLegacyPairing)
            {
                // ECDH だけで作った鍵は、ペアリング時の通信を録られていれば
                // 量子計算機で解かれうる。使えはするので消さずに知らせるだけにする。
                text.Add(new Label
                {
                    Text = "旧方式の鍵です。この PC とペアリングし直すと耐量子の方式に置き換わります。",
                    FontSize = 12,
                    TextColor = Colors.OrangeRed,
                });
            }
            row.Add(text, 1);

            var remove = new Button { Text = "削除", FontSize = 12, Padding = new Thickness(12, 4) };
            string address = pc.Address;
            string name = pc.Name;
            remove.Clicked += (s, e) => RemoveAsync(address, name);
            row.Add(remove, 2);

            var tap = new TapGestureRecognizer();
            tap.Tapped += (s, e) => SelectPc(address);
            row.GestureRecognizers.Add(tap);

            PcList.Add(row);
            PcList.Add(new BoxView { HeightRequest = 1, Opacity = 0.15 });
        }
    }

    void SelectPc(string address)
    {
        if (PairingStore.SelectedAddress == address) return;

        PairingStore.Select(address);
        BuildPcList();
        _ = Toast.Make("つなぐ相手を切り替えました。").Show();
    }

    async void RemoveAsync(string address, string name)
    {
        bool ok = await DisplayAlertAsync(
            "登録の削除",
            $"{(string.IsNullOrWhiteSpace(name) ? "この PC" : name)} の登録を削除します。\n"
            + "もう一度使うには、PC 側の「デバイスの追加」からペアリングし直す必要があります。",
            "削除する", "やめる");
        if (!ok) return;

        // 今その PC に繋がっているなら先に切る。鍵を消したあとに繋がったままだと、
        // 見かけ上は操作できるのに次の接続からいきなり使えなくなって分かりにくい。
        var ble = MainPage.Instance?.Ble;
        if (ble is not null && ble.ConnectedAddress == address)
            await ble.DisconnectAsync();

        PairingStore.Remove(address);
        BuildPcList();
        await Toast.Make("削除しました。").Show();
    }

    private void ContentPage_Appearing(object sender, EventArgs e)
    {
        DeviceName.Text = "端末モデル: " + DeviceInfo.Current.Model;
        UserName.Text = "メーカー: " + DeviceInfo.Current.Manufacturer;
        BuildPcList();
    }

    private void ContentPage_Disappearing(object sender, EventArgs e)
    {
    }
}
