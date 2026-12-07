# 入力と同期の読み方

`MainWindow`は編集画面、設定保存、設定用キーフックを担当する。
実行中の入力やスマホへの通信は次の3クラスを読む。

| クラス | 担当 | 知らないもの |
|---|---|---|
| `RemoteInputController` | 送信元の設定から動作を選び、押下・スライダー・面変更を処理 | 画面の選択状態、送信形式 |
| `PhoneStateSynchronizer` | レイアウト・ラベル・スライダー・音量のフレームを作り、端末へ送信 | ウィンドウ、ボタン押下の実行 |
| `RemoteDeviceSession` | BLEイベントの購読、UIスレッドへの引き渡し、監視タイマー、開始・終了 | 編集画面のコントロール |

## 呼び出しの流れ

受信：`BlePeripheral` → `RemoteDeviceSession` → `RemoteInputController`
→ `PressedButtonTracker` / `Behaviour`。

表示更新：`RemoteInputController.ProfileChanged` → `MainWindow`。
編集中の端末と一致するときだけ画面を追従させる。
PCで編集中の面をスマホへ送る場合は`notifyView: false`とし、編集画面を組み直さない。

送信：編集画面、または認証後のレイアウト要求 → `PhoneStateSynchronizer`
→ `IPhoneStateTransport`（本番は`BlePeripheral`、テストは記録用の代替）。

## 守ること

- 設定参照、動作の実行、音量取得はUIスレッドで行う。BLEイベントの受信側で統一する。
- 宛先は常に明示する。編集中の端末を入力の送信元として使わない。
- レイアウトは先にフレームへ変換する。音量の初期値は`LayoutEnd`の後に送る。
- 面を切り替える前に、その端末の押下だけを解除する。
- 面を切り替えたら音量の送信済みキャッシュを破棄する。Phoneがスライダーを作り直すため、音量が変わっていなくても現在値を再送する。PCからの切替は通知送信後に破棄する。
- 終了時は保存についての判断を済ませてから`RemoteDeviceSession.Stop()`を呼ぶ。

動作保証は`tests/CoreRegression/RuntimeRegression.cs`を参照。
移行経緯や実機での調査記録はルートの`Goal.md`に残っている。

# スライダープロトコル v4

Phone側の操作バーは横方向のジェスチャーを使う。相対deltaは移動したノッチ数
(10dpで1ノッチ)、絶対操作はタッチX座標を0..255へ写像する。中央基準の旧ジョグ速度
方式は置き換えられ、Protocol v4で旧新混在を拒否する。
