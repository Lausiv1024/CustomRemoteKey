using CommunityToolkit.Maui.Alerts;

namespace Phone;

public partial class SettingPage : ContentPage
{
    public SettingPage()
    {
        InitializeComponent();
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

    private void ContentPage_Loaded_1(object sender, EventArgs e)
    {
        DeviceName.Text = "このデバイスの名前(Model)\n" + DeviceInfo.Current.Model;
        UserName.Text = "Manufacturer\n" + DeviceInfo.Current.Manufacturer;
    }

    private void ContentPage_Disappearing(object sender, EventArgs e)
    {
    }
}
