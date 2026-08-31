using System.Diagnostics;

namespace Phone
{
    public partial class MainPage : ContentPage
    {
        bool[,] hapticCooldown;
        private const int ProfileCount = 6;

        //TODO Phase 6: グリッドサイズはプロファイルごとに可変。
        //              Info / State (0x10) で PC から受け取った cols, rows で組み立てる。
        //              それまでの暫定値として既定の 4x5 を使う。
        private const int ButtonCountX = 4;
        private const int ButtonCountY = 5;

        private int ProfileMode = 0;

        public static MainPage Instance { get; private set; }

        public MainPage()
        {
            InitializeComponent();

            for (int i = 0; i < ProfileCount; i++)
            {
                ProfileSelect.ColumnDefinitions.Add(new ColumnDefinition());
                Button but = new Button();
                but.Text = (i + 1).ToString();
                but.Margin = new Thickness(4);
                but.Pressed += OnProfileButtonPressed;
                Grid.SetColumn(but, i);
                ProfileSelect.Children.Add(but);
            }

            hapticCooldown = new bool[ButtonCountX, ButtonCountY];

            for (int i = 0; i < ButtonCountX; i++) ControlButtonDeck.AddColumnDefinition(new ColumnDefinition());
            for (int i = 0; i < ButtonCountY + 1; i++) ControlButtonDeck.AddRowDefinition(new RowDefinition());
            for (int i = 0; i < ButtonCountX * ButtonCountY; i++)
            {
                var button = new Button();

                button.Margin = new Thickness(6);
                button.Released += ControlButtonUp;
                button.Pressed += ControlButtonDown;
                Grid.SetColumn(button, i % ButtonCountX);
                Grid.SetRow(button, i / ButtonCountX);
                ControlButtonDeck.Children.Add(button);
            }

            //TODO 未決: アナログ入力をプロトコルに含めるか決まっていない (Control opcode 0x03)
            Slider slider = new Slider();
            slider.Margin = new Thickness(10);
            Grid.SetRow(slider, ButtonCountY);
            Grid.SetColumnSpan(slider, ButtonCountX);
            ControlButtonDeck.Children.Add(slider);

            Instance = this;
        }

        private Button GetControlButton(int column, int row)
        {
            if (row >= ButtonCountY || column >= ButtonCountX) return null;
            return ControlButtonDeck.Children.Cast<Button>()
                .Where(b => Grid.GetRow(b) == row && Grid.GetColumn(b) == column).FirstOrDefault();
        }

        private void OnProfileButtonPressed(object sender, EventArgs e)
        {
            var button = sender as Button;
            ProfileMode = Grid.GetColumn(button);
            HapticFeedback.Default.Perform(HapticFeedbackType.LongPress);
            //TODO Phase 3: Control opcode 0x02 (プロファイル切り替え) を PC へ送る
        }

        private async void ControlButtonDown(object sender, EventArgs e)
        {
            HapticFeedback.Default.Perform(HapticFeedbackType.LongPress);
            Button button = (Button)sender;
            //TODO Phase 3: Control opcode 0x01 { ProfileMode, buttonId, state = 1 } を PC へ送る
            hapticCooldown[Grid.GetColumn(button), Grid.GetRow(button)] = true;
            await Task.Delay(100);
            hapticCooldown[Grid.GetColumn(button), Grid.GetRow(button)] = false;
        }

        private void ControlButtonUp(object sender, EventArgs e)
        {
            Button button = (Button)sender;
            //TODO Phase 3: Control opcode 0x01 { ProfileMode, buttonId, state = 0 } を PC へ送る
            if (!hapticCooldown[Grid.GetColumn(button), Grid.GetRow(button)])
                HapticFeedback.Default.Perform(HapticFeedbackType.Click);
        }

        private void ContentPage_Disappearing(object sender, EventArgs e)
        {
#if ANDROID
            DeviceDisplay.Current.KeepScreenOn = false;
#endif
            //TODO Phase 3: BLE の接続を切る
            Debug.WriteLine("Disappearing");
        }

        private void ContentPage_Appearing(object sender, EventArgs e)
        {
            DeviceDisplay.Current.KeepScreenOn = true;
        }

        private async void ToolbarItem_Clicked(object sender, EventArgs e)
        {
            await Navigation.PushAsync(new SettingPage());
        }
    }
}
