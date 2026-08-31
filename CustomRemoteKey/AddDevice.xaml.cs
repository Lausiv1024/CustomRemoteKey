using System.Windows;
using System.Windows.Input;

namespace CustomRemoteKey
{
    /// <summary>
    /// AddDevice.xaml の相互作用ロジック
    ///
    /// TODO Phase 5: アプリ層ペアリングのUIとして作り直す。
    ///   - エフェメラルな ECDH 鍵ペアを生成し、公開鍵をQRで表示する
    ///   - スマホがAuth Characteristicへ公開鍵を書き込んだら PairingKey を導出する
    ///   - 双方で導出した6桁の確認コードを表示し、ユーザーに一致を確認させる
    /// TCP + RSA 前提だった旧実装(IP一覧のQR化・RSA鍵生成・アクセスコード)は Phase 0 で削除済み。
    /// </summary>
    public partial class AddDevice : Window
    {
        public AddDevice()
        {
            InitializeComponent();
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) this.Close();
        }
    }
}
