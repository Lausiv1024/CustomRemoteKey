namespace Phone
{
    public partial class App : Application
    {
        public App()
        {
            InitializeComponent();
        }

        // .NET 10 では Application.MainPage が非推奨のため CreateWindow で組み立てる
        protected override Window CreateWindow(IActivationState activationState)
        {
            return new Window(new NavigationPage(new MainPage()));
        }
    }
}
