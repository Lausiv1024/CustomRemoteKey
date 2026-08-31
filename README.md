# CustomRemoteKey

スマホを Stream Deck 的なマクロパッドに変えるアプリ。

スマホ側のボタンを押すと BLE で PC にコマンドが飛び、PC 側がホットキー入力を OS レベルで実行する。
設定のマスターは PC 側に置き、スマホは「表示と入力」に徹する。

設計方針・実装フェーズの詳細は **[Goal.md](Goal.md)** を参照。

## 構成

| プロジェクト | 内容 | ターゲット |
|---|---|---|
| `CustomRemoteKey/` | PC 側。WPF のタスクトレイ常駐アプリ | net10.0-windows10.0.22621.0 |
| `Phone/` | スマホ側。.NET MAUI | net9.0-android / ios / maccatalyst / windows |

通信は **BLE のみ**。GATT ロールは **PC = Peripheral（GATT サーバ） / スマホ = Central**。
ペアリング・認可・暗号通信は OS のボンディングに頼らず、アプリケーション層で行う。

## ビルド

```sh
# PC 側
dotnet build CustomRemoteKey/Desktop.csproj

# スマホ側
dotnet build Phone/Phone.csproj -f net9.0-android
```

`net9.0-android` のビルドには Android SDK の API 35 プラットフォームが必要。
未インストールの場合は次で導入できる。

```sh
dotnet build Phone/Phone.csproj -t:InstallAndroidDependencies -f net9.0-android
```

## 現在の状況

Goal.md の **Phase 1 まで完了**。

- Phase 0: TCP ソケット通信、Wi-Fi Direct、旧 BLE 実装（GATT ロールが逆向き）を削除。
  Shift-JIS 保存だったソースを UTF-8 に変換
- Phase 1: PC 側を .NET Framework 4.7.2 から .NET 10 へ移行。csproj を SDK 形式に。
  TFM に Windows SDK を含めたので、`Microsoft.Windows.SDK.Contracts` なしで
  WinRT の `GattServiceProvider`（Phase 2 で使う）に到達できる
- 両プロジェクトともビルドが通り、PC 側は起動も確認済み

**まだ通信は一切実装されていない。** スマホのボタンを押しても PC には何も送られない。
BLE の実装は Phase 2（疎通スパイク）以降で入る。コード中の `TODO Phase N:` が該当箇所。
