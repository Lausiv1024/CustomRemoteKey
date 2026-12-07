# BLE 認証待ちの回帰テスト

`dotnet run --project tests/BleAuthentication/BleAuthentication.csproj`

スマホで使用する `AuthExchange` を直接コンパイルし、送信停止、応答なし、送信完了前の応答、呼び出し元のキャンセル、送信エラーを確認します。ログ購読や画面更新は不要です。

実際のBluetooth接続、認証失敗後の再接続、診断ON/OFFでの起動、Android/iOSの通知処理はこのテストの対象外です。実機で確認してください。
