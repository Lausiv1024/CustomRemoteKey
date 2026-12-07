# CustomRemoteKey

スマホを Stream Deck のようなマクロパッドに変えるアプリです。スマホのボタン操作を BLE で Windows PC に送り、PC 側でホットキー、テキスト入力、アプリ起動、音声再生、スライダー操作などを実行します。設定のマスターは PC 側にあり、スマホは表示と入力を担当します。

設計判断、プロトコル、フェーズごとの実機検証記録は [Goal.md](Goal.md) にまとめています。

## 構成

| プロジェクト | 役割 | ターゲット |
|---|---|---|
| `CustomRemoteKey/` | Windows PC 側のタスクトレイ常駐アプリ | `net10.0-windows10.0.22621.0` |
| `Phone/` | Android / iOS のスマホアプリ | `net10.0-android` / `net10.0-ios` |
| `CustomRemoteKey.Plugins/` | PC とプラグインが共有する依存なしの契約アセンブリ | `net10.0` |
| `tests/` | 保存、通信、押下状態、設定移行、入力・同期の回帰テスト | .NET 10 |

PC UI は Avalonia、スマホ UI は .NET MAUI です。PC は Windows の WinRT `GattServiceProvider` を使う BLE Peripheral（GATT サーバ）、スマホは Plugin.BLE を使う Central です。通信はアプリケーション層で認証・鍵交換・AES-GCM 暗号化を行い、OS のペアリングやボンディングには依存しません。

## 主な機能

- 6 プロファイルの切り替え
- プロファイルごとの可変グリッド（通常 1〜8、タブレットモード 1〜10）
- ボタンラベル、レイアウト、スライダー定義の PC → スマホ同期
- 絶対値スライダー（音量）と相対値スライダー（スクロール）
- 押下の重複・順序逆転・欠落を考慮した受信状態管理とウォッチドッグ
- ペアリング QR、確認コード、セッション単位の暗号化通信
- 設定の原子的保存、直前内容の `config.json.bak` バックアップ、失敗時の再試行・終了判断
- C# スクリプト実行、外部 `.csx` の再読み込み、実行時間・ループ打ち切り
- `CustomRemoteKey.Plugins` によるプラグイン読み込みとプラグイン設定 UI
- 既知の PC への自動再接続

設定は `%APPDATA%\CustomRemoteKey\config.json` に保存されます。プラグインは `%APPDATA%\CustomRemoteKey\plugins\<name>\` に配置します。

スマホの「設定 → 表示 → 診断表示」で、通信ログ・未設定ボタンの内部番号・端末情報を切り替えられます。初期状態は非表示で、設定はスマホ側に保存されます。ログは非表示中もメモリに最新60件を保持し、有効にすると操作画面で確認できます（アプリ終了時に消えます）。接続状態と接続・切断ボタンは常に表示します。

## 対応環境と準備

### 利用時

- PC: Windows。BLE Peripheral/GATT サーバを提供できる Bluetooth アダプターが必要です。
- スマホ: Android または iOS を対象にしています。ただし iOS は下記のとおり、現時点では実機動作未確認です。
- Android では Bluetooth のスキャン・接続権限が必要です。Android 12 以降では `BLUETOOTH_SCAN` と `BLUETOOTH_CONNECT` を使用します。
- 通信相手を認証するため、初回接続時は PC 側とスマホ側で QR・確認コードを使った登録が必要です。

### 開発・ビルド時

- .NET 10 SDK
- PC 側: Windows SDK と Avalonia の復元済み NuGet パッケージ
- Android 側: .NET MAUI、Android SDK API 36、Android エミュレーターまたは実機を使う場合は ADB
- iOS 側: `net10.0-ios` のクロスコンパイルは Windows でも確認できますが、iOS 実機への配布・実行には Apple のビルド環境と署名が別途必要です

Android SDK API 36 が無い場合は、必要な SDK の導入を次で試せます。

```powershell
dotnet build Phone/Phone.csproj -t:InstallAndroidDependencies -f net10.0-android
```

## ビルド

リポジトリのルートで実行します。

```powershell
# PC 側
dotnet build CustomRemoteKey/Desktop.csproj

# Android 側
dotnet build Phone/Phone.csproj -f net10.0-android

# iOS 側（Windows でのコンパイル確認）
dotnet build Phone/Phone.csproj -f net10.0-ios
```

`Phone/Phone.csproj` は Android と iOS のみを対象にしています。Windows、Mac Catalyst、Tizen の MAUI ヘッドは含めていません。

## 検証済み範囲

### 自動テスト

次の一括スクリプトは、1 件でも失敗すると非ゼロ終了します。

```powershell
pwsh -File tests/Run-Regression.ps1
```

現在の検証記録では、保存・終了判断 21 ケースと、通信・押下状態・設定移行・入力同期 38 ケースの計 59 ケースが成功しています。BLE 認証 5 ケースは別枠です。詳細は [回帰テストの説明](tests/CoreRegression/README.md) と [保存テストの説明](tests/ConfigPersistence/README.md) を参照してください。

このテストは実際の GATT 接続、Bluetooth ドライバー、OS へのキー入力、UI イベント配線、タイマーの実スケジューリング、認証ハンドシェイク全体を保証しません。

### 実機・画面確認

| 対象 | 確認日 | 確認した範囲 |
|---|---|---|
| Pixel 7a（Android 17） | Goal.md の Phase 5 / 6 記録 | BLE 接続、認証、暗号化、MTU、ボタン入力、PC からの通知、スライダー通信 |
| Galaxy Tab S9 FE（SM-X510） | 2026-09-07 の記録を含む | 自動再接続、可変グリッド、スライダー、接続相手ごとのルーティング、認証、双方向の面切替、ラベル・音量同期、PC UI との連携 |
| Windows PC | 2026-09-07 の記録を含む | Desktop ビルド警告 0・エラー 0、PC UI、BLE Peripheral、実機との同期・入力 |

上表は記録にある操作の確認範囲です。全 Bluetooth アダプター、全 Android 端末、複数台同時接続、長時間稼働、電源断・ディスク故障からの復旧を保証するものではありません。

## iOS の状態

iOS 向けの共通コード整理と `net10.0-ios` のコンパイル確認は済んでいます。Android 固有の広告バイト解析や GATT キャッシュ更新は iOS 経路から外しています。

一方、Mac・iPhone がないため、次は未確認です。

- iOS 実機でのビルド、署名、インストール、権限ダイアログ
- CoreBluetooth による PC の探索・接続・再接続
- QR からの接続、MTU、認証・暗号化、レイアウト同期
- バックグラウンド時の Central 動作

したがって、iOS を「対応済み」とは扱わず、現状は準備工事とコンパイル確認までです。

## 既知の制約

- PC 側は Windows 専用です。Linux と macOS は現時点の対象外です。
- Windows が広告に RPA（ランダム・リゾルバブル・プライベート・アドレス）を使う場合があるため、QR の BLE アドレス直結だけでは接続できません。スキャン経路を本線とし、アドレス直結は利用できる場合の短縮経路として扱います。
- PC とスマホの同時接続を前提にした相手別ルーティングは実装済みですが、2 台のスマホを同時接続した実機検証は未実施です。
- PC アプリを終了しても Windows が GATT 登録を保持し、スマホからは一時的に応答しているように見えることがあります。PC プロセス停止の検知と自動再接続の挙動にはこの OS 側の制約があります。
- BLE の MTU が小さい場合、ラベルは文字単位で切り詰められます。分割転送は実装していません。現行の実機確認では必要な MTU を確保できています。
- PC UI の一部 Avalonia `MenuItem` は UI Automation の `InvokePattern` を公開しません。実マウス操作はできますが、スクリーンリーダーや一部の自動操作では制約があります。
- トレイアイコンは現時点で暫定画像です。
- 自動復旧用のバックアップからの設定復元は実装していません。`config.json.bak` は直前内容の保持用です。
- スクリプトの `goto` ループと無限再帰は、通常のループ打ち切りの対象外です。

詳しい設計上の理由や未決事項は [Goal.md](Goal.md)、入力・同期の責務分担は [Runtime/README.md](CustomRemoteKey/Runtime/README.md) を参照してください。

## 開発時の検証

```powershell
# 回帰テスト
pwsh -File tests/Run-Regression.ps1

# PC ビルド（依存関係の復元済み環境）
dotnet build CustomRemoteKey/Desktop.csproj --no-restore -v quiet
```

上記の実行結果は、その時点の環境・接続端末・Bluetooth ドライバーに依存します。ソースの確認、ビルド、自動テスト、実機動作はそれぞれ別の検証範囲として扱ってください。
