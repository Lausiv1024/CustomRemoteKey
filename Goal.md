# CustomRemoteKeyについて現状考えているゴール。

## 完成形
- スマホを「Stream Deck的なマクロパッドに変えるアプリ」
- スマホ側のボタンを押すと、BLEでPCにコマンドを飛ばし、PC側がホットキー入力をOSレベルで実行。
- PC側はタスクトレイ常駐。**設定のマスターはPC側**に置き、スマホは「表示と入力」に徹する。
- プロファイルは6面。切り替えはスマホ側から行い、PCへ通知する。
- **プロファイルごとにボタンの数（グリッドの列数×行数）を変更できる。**
  既定は 4×5 = 20ボタン。細かい要件（上限、リサイズ時の割り当て引き継ぎ等）は
  Phase 5あたりで実物を触りながら固める。ただし
  **プロトコルとデータモデルは最初からレイアウト可変を前提に作る**（後から入れると作り直しになるため）。
- **ボタンに加えてスライダー(連続値入力)も置ける。**
  スライダーごとに「絶対値(フェーダー型)」と「相対値(ジョグダイヤル型)」を選べる。
  本数はプロファイルごとに可変。詳細な割り当て先は Phase 6 で詰める。
- ボタンに割り当てる動作(Behaviour)は差し替え可能な形にする。
  - 当面: ホットキー入力 / 音声再生
  - 将来: アプリ起動、テキスト入力、任意コマンド実行

## 対応プラットフォーム
| | 対象 | 備考 |
|---|---|---|
| PC | **Windows のみ** | BLEはWinRT API依存。Linux/macOSは当面ゴールに含めない |
| スマホ | **Android / iOS** | Plugin.BLEをCentralとして使うので共通コードで済む |

Avalonia化の狙いは「WPF/.NET Frameworkから脱却して将来の選択肢を残す」ことであって、
PCのマルチプラットフォーム対応そのものは現時点のゴールではない。

## アーキテクチャ
### 決定事項
- Android / iOS : .NET MAUI (.NET 10)
- PC : **.NET 10 + WPF** に移行 → その後 **Avalonia** へ（段階移行。フェーズ参照）
- 通信は **BLEのみ**。TCP・Wi-Fi Directは使用しない（既存実装は削除する）
- 互いを認証。鍵交換を行い暗号通信を行う
- **GATTロール: PC = Peripheral(GATTサーバ) / スマホ = Central**

### GATTロールをこの向きにした理由
- スマホ側の Plugin.BLE 3.1.0 に **Peripheral APIが存在しない**。
  Centralなら追加実装ゼロでAndroid/iOSとも同一コードで動く。
  （逆向きにするとAndroidは `BluetoothGattServer` の自前バインド、iOSは `CBPeripheralManager` で別実装が必要）
- PC(Windows)は `Windows.Devices.Bluetooth.GenericAttributeProfile.GattServiceProvider` で
  標準APIのままGATTサーバになれる。
- ボタン押下が **Central → Peripheral の Write** になり、最短経路・最低レイテンシで送れる。
- 設定のマスターがPCなので、**PC → スマホ の Notify** でレイアウトを配信するのが自然な向きになる。

> 注意: 直近のコミット `d28639d` は逆向き（スマホ=Peripheral）で書かれている。
> `Phone/BLEServer.cs` と `CustomRemoteKey/Networking/BLEClient.cs` は**両方とも破棄**し、
> この方針で書き直す。

## BLE GATT設計
Service / Characteristic のUUIDは新規に採番する（既存コードの `12345678-...` は仮値なので破棄）。

| 役割 | UUID | プロパティ | 向き |
|---|---|---|---|
| Service | `074a67bf-6c46-4d99-b802-6f5e15bceaba` | — | — |
| Auth | `0985bbbe-c3de-4951-af0f-15fb45a83fc4` | Write / **Notify** | Central ⇄ Peripheral |
| Control | `abd9d14b-2cd2-40d6-b6b0-aab888f87564` | **WriteWithoutResponse** | Central → Peripheral |
| State | `efb7067d-ae62-4585-a95d-4df358b5510a` | Notify | Peripheral → Central |
| Info | `49f804bc-a591-4948-b0c5-803fa120a807` | Read | Peripheral → Central |

- **アドバタイズに Service UUID は載らない (Phase 2b で判明)**。
  Windows の `GattServiceProvider` はカスタムサービスの UUID をアドバタイズに含めない。
  実測では Windows のデバイス名 (`CompleteLocalName`) と無関係な 128bit UUID しか出ない。
  **したがって Service UUID によるスキャンフィルタでは原理的に発見できない。**
  サービスの有無は接続後の GATT 探索でしか判定できない。
  → 対策は「**ペアリング QR に PC の BLE アドレスを載せ、以降はアドレス直結**」。
    スキャンに頼らないので確定的かつ高速。初回ペアリング前のスキャンは
    候補に順に接続してサービスの有無を見るフォールバックで凌ぐ。
  → **Phase 5b の実機検証で有効性を確認済み。**
    `Windows は広告にアダプタの公開アドレスをそのまま使う`ので、
    `BluetoothAdapter.BluetoothAddress` を QR に載せればスマホから直結できる
    (ランダムアドレスではない)。実測はアドレス直結が 186〜569ms、
    そこから MTU 交渉・Info 読み取り・レイアウト受信まで含めて**接続完了まで約 800ms**。
    スキャン経路 (最大 8 秒のスキャン + 候補への順次接続) とは比較にならない。
    Plugin.BLE が組み立てるデバイスIDも期待どおり
    `00000000-0000-0000-0000-cc4740fd0c35` の形になっていた。
- `Info` はプロトコルバージョン・PC名・**各プロファイルのグリッドサイズ (cols, rows) × 6面** を返す。
  スマホは接続直後にこれを読んで画面を組み立てる。将来の互換性判定にも使う。
- **全CharacteristicのProtection Levelは `Plain`**。OSのペアリングは要求せず、
  暗号と認証はすべてアプリケーション層で行う（後述）。

### Control（入力 / 固定長・低レイテンシ）
```
byte0 : opcode
byte1 : profile   (0-5)
byte2 : id        (buttonId または sliderId)
byte3 : 値        (opcode により意味が変わる)
```
| opcode | byte2 | byte3 | 内容 |
|---|---|---|---|
| `0x01` | buttonId | 0=release, 1=press | ボタン押下/離し |
| `0x02` | — | — | プロファイル切り替え (byte1のみ有効) |
| `0x05` | — | — | レイアウトの再送要求 ✅ 実装済み |
| `0x03` | sliderId | value (uint8, 0-255) | スライダー **絶対値** |
| `0x04` | sliderId | delta (int8, -128..127) | スライダー **相対値** |

`buttonId` は1バイトなので最大256ボタンまで表現できる。グリッドやスライダー本数を
可変にしても **Controlのフォーマットは変えなくてよい**（4バイト固定長のまま）。

WriteWithoutResponse を使い、ACKを待たない。取りこぼしよりレイテンシを優先する。
ただし **press/release の対が壊れるとキーが押しっぱなしになる**ため、
PC側は最後の press から一定時間で強制 release するウォッチドッグを持つ。

**押しっぱなし中のキープアライブ (必須)**

スマホは押しっぱなしの間、**500ms ごとに同じ press を再送する**。
PC 側は押下中に届いた press を「継続の合図」として扱い、タイムスタンプだけ更新して
Behaviour は再発火しない。

これが無いと PC 側は「長押しの継続」と「release の取りこぼし」を区別できず、
ウォッチドッグが正当な長押しを打ち切ってしまう (実際に発生した)。
キープアライブがあるので、ウォッチドッグの猶予は 1.5 秒 (3 回連続の欠落) まで詰められる。

release は落とすと押しっぱなしになるので **20ms 間隔で二重送信**する。
PC 側の press/release は冪等なので、重複しても安全。

**スライダーの送信規約**

スライダーは値の *ストリーム* を生む。UI の変更イベントを素通しすると BLE を溢れさせ、
ボタン入力やキープアライブを詰まらせるので、送信側で必ず絞る。

- **送信は最大 30回/秒 (33ms間隔)**。その間の変化は最新値に畳む
  (絶対値は最後の値、相対値は差分の合計)。
- 値が変わっていなければ送らない。
- **指を離した時点の値は必ず送る**。絞りの都合で最終値が落ちると、
  絶対値スライダーでは表示と実際がずれたままになる。
- 取りこぼしの影響が両者で違う。**絶対値は次のパケットで自己修復する**が、
  **相対値は落ちた分がそのままズレとして残る**。相対値の方は
  1回の delta を大きくしすぎないほうが安全。
- 押しっぱなしのキープアライブと同じ書き込み経路を共有するので、
  スライダーの連続送信がキープアライブを飢えさせないこと。

### State（PC → スマホ の同期 / Notify）
| opcode | 内容 |
|---|---|
| `0x10` | レイアウト送信開始 **{profile, cols, rows, sliderCount}** ✅ 実装済み |
| `0x11` | ボタンラベル {profile, buttonId, UTF-8文字列} ✅ 実装済み |
| `0x16` | スライダー定義 {profile, sliderId, mode(0=絶対/1=相対), UTF-8ラベル} |
| `0x12` | レイアウト送信終了 {profile} ✅ 実装済み |
| `0x13` | プロファイル変更通知（PC側都合で切り替えた場合） |
| `0x15` | スライダー現在値 {profile, sliderId, value} |
| `0x14` | エラー / 認可拒否 |

`0x10` がグリッドサイズとスライダー本数を運ぶので、**スマホ側はボタン数もスライダー
本数も一切ハードコードしない**。PC側で構成が変更されたら、そのプロファイルの
`0x10`〜`0x12` を再送し、スマホはそれを受けて画面を組み直す。

`0x15` は **絶対値スライダーのためにある**。他のアプリで音量が変わったときに
ツマミが実際とずれたままになるのを防ぐ。接続直後の初期値取得にも使う。
相対値スライダーには不要 (指を離せば中央に戻るため状態を持たない)。

**ラベル同期は Phase 6 に先行して実装済み。**

- **接続時の一括送信**: スマホが State を購読した時点で、全プロファイルの
  `0x10`〜`0x12` を送る。永続化した設定がそのまま反映される
- **空ラベルは送らない**。代わりに `0x10` を受けた側がそのプロファイルの
  ラベルを一旦破棄する。これが無いと PC 側で消したラベルが残ってしまう
- **単発の push**: PC の「ボタン名」欄で Enter を押すと `0x11` を1件だけ送る。
  編集中に即座に確認したいとき用
- スマホは受け取ったラベルをプロファイル別に保持し、プロファイルを切り替えても
  正しく表示する。ラベルが未設定のボタンは通し番号を出す

残り (Phase 6a) も**完了**。`0x10` の cols/rows でスマホがグリッドを組み直す。

**フラグメント分割はやらないことにした (Phase 6 の仕様検討で決定)。**
BLE のデフォルト MTU は 23 バイト (実質 20) なので当初は分割を予定していたが、
数えてみると必要になるのは MTU が極端に小さいときだけだった。

```
1 フレーム = ヘッダ 3B + ラベル 64B + GCM のカウンタ 8B とタグ 16B = 91B
Notify に載る量 = MTU - 3
```

つまり **MTU 94 以上なら 64B のラベルは分割せずに載る**。要求している MTU は 247、
Pixel 7a の実測は 517 で、どちらも桁が違う。そもそも GCM のオーバヘッドが 24B ある
時点で、MTU 23 のままでは**空のフレームすら送れない**ので、Phase 5d の暗号化は
MTU 交渉の成功に既に依存している。分割を足しても救えるケースが無い。

代わりに 6a では次をやる:

- PC 側で `GattSession.MaxPduSize` を読み、実際に載る長さを知る
- 載らないラベルは文字単位で切り詰め、**切り詰めたことをログに出す**
  (上限が MTU 由来になっただけで、切り詰め自体は前からしていた)
- `MaxPduSize` が 94 未満なら警告を出す

**分割を入れる条件**: 実機で `MaxPduSize < 94` を観測したとき、または
64B を超えるラベルを扱いたくなったとき。それまでは作らない。

## Phase 6 の仕様 (着手前に確定)

Phase 5 と同じく 6a〜6e に分け、各段で実機検証してからコミットする。

### グリッドサイズ

- 範囲は **列 1〜8 / 行 1〜8**。プロファイルごとに変えられる。
- 既定は今までどおり 4×5。実機で触った感触では、Pixel 7a の縦画面は
  6 列で既にかなり細い。**上限まで使えるが常用は 4〜5 列**という位置づけ。
- **大画面向けに上限を上げる `LargeGrid` を持つ (6b)。** 有効にすると
  **列 1〜10 / 行 1〜10** まで使える。タブレットのように画面が広い端末で、
  8×8 では足りない場合のための逃げ道。UI 上は「タブレットモード」と出す。

  - **デバイスごとの設定** (`DeviceConfig.LargeGrid`)。プロファイルごとではない。
    画面の広さは端末の性質なので、5e で複数台登録できるようになった今、
    「スマホは 8×8 / タブレットは 10×10」が同じ config に共存する。
  - 切り替えは PC の設定画面。スマホ側には設定を置かない。

#### 上限を守る役割を分ける

**製品としての上限を知っているのは PC だけ。** 6a で決めた
「範囲を守るのは PC 側」を崩さない。

| | 役割 | 値 |
|---|---|---|
| **PC** (`ProfileConfig.EnsureSize`) | 製品としての上限 | 8×8、`LargeGrid` で 10×10 |
| **スマホ** (`BuildDeck`) | 暴走を防ぐだけ | `cols × rows ≤ 256` |

スマホ側にも製品の上限を持たせると、モードが増えるたび両側を揃える必要が出て、
ずれた瞬間に 6a で潰した「押したボタンと違うキーが発火する」が復活する
(`buttonId = row*cols+col` なので列数の食い違いは致命的)。

スマホ側の 256 は恣意的な数字ではなく、**`buttonId` が 1 バイトである以上
どうやっても超えられない天井**。つまりスマホは「プロトコル上ありえない値」だけを
弾き、8 や 10 という製品仕様は一切知らない。モードが増えても PC だけ直せばよい。

#### 上限を上げると接続時のレイアウト送信が伸びる

6a の実測は **32 フレームに 238ms** (約 7.4ms/フレーム)。
全ボタンにラベルを付けた場合の 6 面ぶんの目安:

| グリッド | ラベル数 | 接続時の送信 |
|---|---|---|
| 4×5 (既定) | 120 | 約 0.9 秒 |
| 8×8 | 384 | 約 2.9 秒 |
| 10×10 | 600 | 約 4.5 秒 |

空ラベルは送らないので実際はもっと短いが、**上限まで埋めると接続後に
ラベルが揃うまで数秒かかる**。今は全プロファイルを一括送信しているので、
気になったら「今の面を先に送り、残りは後追い」に変えられる。
10×10 を解禁するなら顕在化する話なので、ここに記録しておく。

### ボタンの割り当ては座標で持つ (schema v2)

今の `ButtonConfig` は**フラットな List で添字 = `row*cols+col`**。
このまま列数を変えると全ボタンが横にずれ、`EnsureSize()` が末尾を `RemoveRange`
するので割り当てが消える。グリッド可変 UI を付ける前にここを直す。

```
4列           3列にすると (今のまま)        3列にすると (座標保持)
 A B C D       A B C                        A B C
 E F G H  -->  D E F   全部ずれる            E F G   位置は保たれる
 I J K L       G H I   J K L は消える        I J K   D H L は隠れるが残る
```

- `ButtonConfig` に `Col` / `Row` を持たせ、`Buttons` は**座標で引く**。
- **グリッドの外に出たボタンは消さずに残す。** 縮めた分は画面から消えるだけで、
  広げ直せば戻ってくる。誤って縮めても失われない。
- **空のボタン (ラベルも Behaviour も無い) は保存しない。**
  そうしないと隠れたボタンが溜まって設定ファイルが太る。
- 読み込み時に `Version` を見て 1 → 2 を移行する。
  旧形式の添字 `i` は `col = i % cols`, `row = i / cols` に割り当てる。
- **BLE 上の `buttonId` は今までどおり `row*cols+col`。** 送信時に計算するので
  Control の 4 バイト固定長は変えなくてよい。

  ただしこれは「両者が同じ cols を知っている」前提。PC 側でグリッドを変えた瞬間、
  スマホが古い cols のままだと押下が別のボタンに化ける。対策は 2 つ:
  - グリッド変更時に、そのプロファイルの `0x10`〜`0x12` を即座に再送する
  - **同時に、押下中のボタンを全て強制 release する。**
    化けたキーが押しっぱなしで残るのがいちばん困る

### スライダー

- **1プロファイルあたり 0〜2 本。** ボタングリッドの下に全幅の横スライダーを積む。
  0 本ならその領域ごと消えるので、今までと同じ見た目になる。
- 定義は PC から配る。`0x10` の `sliderCount` に本数が入っているので、
  **スマホは本数もハードコードしない**。

  | フレーム | 向き | 形 |
  |---|---|---|
  | `0x16` スライダー定義 | PC → スマホ | `[0x16][profile][sliderId][mode][UTF-8 ラベル]` |
  | `0x15` 現在値 | PC → スマホ | `[0x15][profile][sliderId][value]` |
  | `0x03` 絶対値 | スマホ → PC | `[0x03][profile][sliderId][value 0-255]` |
  | `0x04` 相対値 | スマホ → PC | `[0x04][profile][sliderId][delta int8]` |

  `mode` は `0=絶対 / 1=相対` (`SliderMode` の値と同じ)。
  `0x16` は `0x10`〜`0x12` の一括送信に混ぜて送る。

- 送信レートは既定のとおり **最大 30回/秒 (33ms)**、指を離した時点の値は必ず送る、
  キープアライブを飢えさせない (「スライダーの送信規約」参照)。

### スライダーの動作 (6d で実装するのは 2 つ)

- **音量 (絶対値)**: `IAudioEndpointVolume::SetMasterVolumeLevelScalar`。
  0〜255 を 0.0〜1.0 に写す。
  `0x15` の現在値は **500ms 間隔のポーリング**で拾う。COM のコールバック
  (`IAudioEndpointVolumeCallback`) の方が筋は良いが、UI スレッドへの
  マーシャリングが絡むので、まずは素直なポーリングで様子を見る。
  変化が 1 ステップ以下なら送らない。
- **スクロール (相対値)**: `SendInput` の `MOUSEEVENTF_WHEEL`。delta にノッチ (120) を掛ける。

他の割り当て先 (マイク感度・輝度・タイムライン移動・Undo/Redo 連打・ブラシサイズなど)
は `SliderBehaviour` を足すだけで済む形にしておき、Phase 7 以降で追加する。

## セキュリティ / ペアリング方針
**OSのBLEペアリング(ボンディング)は使わない。** 以前試した際に安定して動作しなかったため、
ペアリング・認可・暗号通信をすべてアプリケーション層で行う。
BLEリンクは平文のまま扱い、その上に独自のセキュアチャネルを載せる。

副次的な効果として、Windows側の全Characteristicを `GattProtectionLevel.Plain` にできるので、
`GattServiceProvider` まわりで一番不安定な部分を踏まずに済む。

守りたい性質は次の3つ。**最優先は(2)**。PCは受け取ったコマンドでOSレベルのキー入力を
実行してしまうので、認証されていない相手のコマンドを実行しないことが何より重要。

1. 機密性 : ボタン操作の内容が傍受されない
2. **認証・完全性 : ペアリング済みのスマホ以外からのコマンドを実行しない / 改竄されたコマンドを実行しない**
3. リプレイ耐性 : 記録されたパケットを再送されてもキー入力が再現されない

### 使用するプリミティブ
独自の暗号方式は作らない。すべてBCL標準の範囲で足りる。

| 用途 | 実装 |
|---|---|
| 鍵合意 | `ECDiffieHellman` (nistP256) |
| 鍵導出 | `HKDF` (SHA-256) |
| 認証付き暗号 | `AesGcm` (256bit) |
| MAC | `HMACSHA256` |
| 定数時間比較 | `CryptographicOperations.FixedTimeEquals` |

**Pixel 7a (Android 17) の実機で検証済み** (Phase 5a):
`AesGcm.IsSupported=True` / ECDH+HKDF で双方が同じ鍵を導出 / AES-GCM の往復 OK。
**AES-CBC + HMAC のフォールバックは不要**。

なお `ECDiffieHellman.DeriveKeyFromHkdf` は存在しない。
`DeriveRawSecretAgreement` で生の共有秘密を取り出し、`HKDF.DeriveKey` を明示的に掛ける。
`DeriveKeyFromHash` 系は HKDF ではないので使わないこと。

現行の「RSA-PKCS1v1.5 + AES-CBC + IV固定」は全廃する。

### 初回ペアリング
OSのNumeric Comparisonが使えなくなるため、**中間者攻撃を防ぐOOB(帯域外)チャネルが別途必要になる**。
ここに既存のQR実装を充てる。前回「QR廃止推奨」と書いたのはOSペアリングを使う前提だったためで、
アプリ層に寄せる以上 **QRは残して主経路にする**。

1. PCが `AddDevice` を開いた時点でエフェメラルなECDH鍵ペアを生成し、
   **公開鍵と PC の BLE アドレスをQRで表示**する（既存のQR生成・読み取りの導線を流用）。
   BLEアドレスを載せるのは、Service UUID でスキャンできないため
   （上記「アドバタイズに Service UUID は載らない」参照）。
   スマホはこのアドレスを保存し、以降は `ConnectToKnownDeviceAsync` で直接繋ぐ。
2. スマホがQRを読み、自分のECDH鍵ペアを生成してAuth Characteristicへ公開鍵を書き込む。
3. 双方でECDH共有秘密を計算し、長期鍵を導出する。
   `PairingKey = HKDF(sharedSecret, salt = pcPub || phonePub, info = "CRK-pair-v1", 32byte)`
4. 双方が `HKDF(..., info = "CRK-confirm-v1")` から**6桁の確認コード**を導出し、
   PC画面とスマホ画面の両方に表示してユーザーが一致を目視確認する。
5. 一致したらPCはデバイスID・表示名・`PairingKey` を設定ファイルに、
   スマホは `SecureStorage` に保存する。

手順4は、手順1のQRを読ませている時点で中間者は排除できているので本来は冗長。
ただし**QRを使えない端末向けのフォールバック経路**（手順1を飛ばして6桁確認だけで成立させる）を
用意するため、常に計算・表示する形にしておく。

#### QRの中身 (Phase 5b で確定)
```
CRK1:<base64(pubX||pubY)>:<BLEアドレスの16進12桁>
```
BLEアドレスはコロン無しの大文字16進。Plugin.BLE の Android 実装はMACの6バイトを
Guidの末尾6バイトに置いたものをデバイスIDにしているので、同じ規則で組み直せば
スキャンを飛ばして `ConnectToKnownDeviceAsync` で直結できる。
**iOSのデバイスIDは端末ごとに割り振られる別物なのでこの変換は使えない**（Phase 9 の課題）。

#### Auth のメッセージ (Phase 5b で確定)
| opcode | 向き | 内容 |
|---|---|---|
| `0x01` PAIR_REQUEST | Phone → PC (Write) | `[1..64]` スマホの公開鍵 / `[65..]` 端末名 (UTF-8, 任意) |
| `0x02` PAIR_RESPONSE | PC → Phone (Notify) | `[1]` status / `[2..17]` デバイスID (status=OK のときのみ) |

status: `0x00` OK / `0x01` PCがペアリング画面を開いていない / `0x02` 要求が不正。

- **デバイスIDはPCが採番してPAIR_RESPONSEで返す。** Phase 5c の HELLO でスマホが
  これを名乗り、PCはどの `PairingKey` で検証するかを引く。
- **PAIR_REQUEST の端末名は、この時点では未認証。** PC側の登録名の初期値にするだけで、
  ユーザーが確認コードの画面で書き換えられる。
- **ペアリング要求を受け付けるのは `AddDevice` を開いている間だけ。** それ以外は
  `0x01` を返して拒否する。総当たりでペアリングを仕掛けられないようにするための線引き。
- Auth の応答Notifyは、Writeの deferral を閉じてから出す。書き込みの処理中に
  同じcharacteristicへ通知を投げると、Windowsのスタック内で待ち合わせる恐れがある。
- 確認コードでユーザーが「一致しない」を選んだ場合、鍵ペアごと作り直してやり直す。

### 接続のたびのセッション確立（Auth Characteristic上）
`PairingKey` を長期鍵として、接続のたびに新しいセッション鍵を作る。
長期鍵そのものは絶対に線に流さない。

```
1. Phone → PC   HELLO     { deviceId, nonceC (16B) }
2. PC → Phone   CHALLENGE { nonceS (16B) }                        (Notify)
3. 双方         SessionKey = HKDF(PairingKey,
                                  salt = nonceC || nonceS,
                                  info = "CRK-session-v1", 32B)
4. Phone → PC   CONFIRM   { HMAC(SessionKey, "client" || nonceC || nonceS) }
5. PC → Phone   ACCEPT    { HMAC(SessionKey, "server" || nonceC || nonceS) }   (Notify)
```

- 手順4の検証が通るまで、PCは **Control Characteristicへの書き込みを一切受け付けない**。
  未認証の接続からのWriteは黙って捨てる。
- 手順5でスマホ側もPCを検証する。これで相互認証になる（偽PCに繋がされても気付ける）。
- HMACの比較は必ず `CryptographicOperations.FixedTimeEquals` で行う。
- 切断・再接続のたびにセッション鍵を破棄して1からやり直す。

#### Auth のメッセージ (Phase 5c で確定)
| opcode | 向き | 内容 |
|---|---|---|
| `0x03` HELLO | Phone → PC (Write) | `[1..16]` デバイスID / `[17..32]` nonceC。全 33 バイト |
| `0x04` CHALLENGE | PC → Phone (Notify) | `[1..16]` nonceS。全 17 バイト |
| `0x05` CONFIRM | Phone → PC (Write) | `[1..32]` HMAC(`"client"`)。全 33 バイト |
| `0x06` ACCEPT | PC → Phone (Notify) | `[1..32]` HMAC(`"server"`)。全 33 バイト |
| `0x07` AUTH_FAIL | PC → Phone (Notify) | `[1]` reason |

reason: `0x01` 知らないデバイスID / `0x02` 長さ不正 / `0x03` HELLOより先にCONFIRMが来た /
`0x04` HMAC不一致 / `0x05` 失敗が続いたため締め出し中。

実装して分かったこと:

- **失敗の通知は State の `0x14` ではなく Auth の `0x07` に載せた。** スマホは Auth の応答を
  待っているので、待ち受けと別の characteristic に返すと、どの要求への応答なのか
  対応づけられない。
- **Windows には Peripheral 側から LE リンクを切る API が無い。** 「数回失敗したら接続を切る」は
  実現できないので、代わりに **3回失敗したらその接続からの Auth を30秒受け付けない**。
- **スマホごとの識別には `GattWriteRequestedEventArgs.Session.DeviceId.Id` を使う。**
  実測値は `BluetoothLE#BluetoothLE<PCのアドレス>-<スマホのアドレス>` で、
  相手ごとに別の値になる。ただしスマホ側は **RPA (ランダム化されたアドレス)** なので
  接続のたびに変わる。永続的な身元は HELLO の `deviceId` の方で、この文字列は
  「今繋がっている接続」を指すだけのものとして使う。
- 切断の検知は `GattSession.SessionStatusChanged` が `Closed` になったところで拾い、
  セッションを破棄する。破棄しないと、同じアドレスを名乗る相手が認証済みの状態を
  そのまま引き継げてしまう。
- **購読の検知 (`SubscribedClientsChanged`) でレイアウトを送るのはやめた。**
  購読は認証より前に済むので、未認証の相手にボタン名が渡ってしまっていた。
  レイアウトは Control 経由の再送要求 (`0x05`) にだけ応える。
  Phase 4 から続いていた「接続のたびに2回送る」も、これで1回になった。

### Control / State の暗号化
確立した `SessionKey` でAES-GCMを掛ける。

- **nonceは12バイト = 4バイトの方向タグ + 8バイトの単調増加カウンタ。**
  方向タグでスマホ→PCとPC→スマホを分離し、同じ鍵で同じnonceが二度使われないようにする。
  **GCMはnonce再利用で鍵が破れる**ので、実装上いちばん慎重にやるのはここ。
- カウンタはセッション鍵と1対1に紐づく。セッションを張り直せば鍵が変わるので0に戻してよい。
- 受信側は**カウンタが直前の値以下なら破棄**する。これでリプレイを防ぐ。
- 送信フォーマット: `[counter (8B)] [ciphertext] [tag (16B)]`
  Controlは平文4バイトなので合計28バイト。MTU 247を要求していれば余裕がある。

実装して分かったこと (Phase 5d):

- **方向タグは `"CTRL"` (スマホ→PC) と `"STAT"` (PC→スマホ)。** Control と State は
  そもそも向きが1対1に対応しているので、characteristic の名前をそのままタグにした。
  タグは線に載せない (どちらの characteristic で届いたかで決まる)。
- **counter は平文のまま載せる。** 受信側が nonce を組み立てるのに必要なため。
  ただし counter は nonce の一部なので、書き換えられればタグの検証で落ちる。
  実際に全バイトを1ビットずつ反転させて、counter 部分も含め全て弾かれることを確認した。
- **AAD は使わない。** 方向も counter も nonce に入っているので、AAD に重ねても増える保護が無い。
- **State は購読者ごとに、その接続の鍵で暗号化して個別に Notify する。**
  `NotifyValueAsync(buffer, client)` で宛先を指定する。ブロードキャストにすると
  複数台繋がったときに鍵を1つに決められない。副作用として、未認証の接続には
  State が1フレームも届かなくなる。
- **`SendProfileChangeAsync` だけが `_writeLock` を通さず直接書いていた。**
  5d 以降はここが counter の採番ずれ = nonce 再利用に直結するので、送信経路を全部揃えた。
  **Control を送る経路を増やすときは必ず `WriteControlAsync` を通すこと。**
- counter が `ulong` を一周する状況では送信を止める。回すくらいなら送らない。
- **Info は平文のまま。** 認証前の生存確認に使うので暗号化できない。
  PC 名とグリッドサイズが未認証の相手に見える。実害は小さいと判断して据え置く。
- フレーム長の実測: Control 28B、ラベル最大長 (UTF-8 40文字) の State で 90B。
  MTU 247 に対して余裕がある。

### 廃止するもの
- アクセスコードの `114514` 決め打ち、および代入されるだけで検証されていない `currentAccessKey`
- デバイスごとのRSA鍵ペア毎回生成と `DeviceProperty.PubKeyXML` / `PrivateKeyXML`
- `Server.HandleData` / `MainPage.sendEncryptionData` の `StreamWriter.Write(byte[])`
  （`"System.Byte[]"` という文字列を暗号化して送っていた箇所。移植しない）

## データモデルと永続化
- 設定のマスターはPC。`%AppData%\CustomRemoteKey\config.json` に保存（System.Text.Json）。
- 保持する内容
  - `devices[]` : デバイスID / 表示名 / BLEアドレス / `PairingKey` / 登録日時 / `profiles[]`
  - **`profiles[]` はデバイスごとに持つ**。端末によって画面サイズが違うので
    グリッドサイズを変えられるようにするため。6面。
  - `profiles[n]` : `{ cols, rows, buttons[], sliders[] }`
  - `buttons[]` : `{ label, behaviour { type, params } }` を `cols*rows` 個
  - `sliders[]` : `{ label, mode(絶対/相対), behaviour { type, params } }` を可変個
- **固定長配列 `[6,20]` は使わない。** 現行の `DeviceProperty` は `BehaviourBase[6,20]` /
  `string[6,20]` を直に持っていて、これがボタン数可変を阻む。
  可変長リスト + グリッドサイズを持つ形に置き換える。
  PC側のUIも `ButtonCountX` / `ButtonCountY` の定数をやめ、プロファイルの値からグリッドを組む。
- **Behaviourの「データ」と「設定UI」を分離する**。
  現状の `InputHotKey` は WPF の `Button` / `TextBlock` / `DispatcherTimer` を自分で抱えており、
  これがシリアライズできない直接の原因になっている（`[JsonIgnore]` だらけなのはその名残）。
  - `HotKeyBehaviour`（POCO・シリアライズ対象・UI非依存）
  - `HotKeyBehaviourView`（設定UIの構築。WPF実装 → 後にAvalonia実装へ差し替え）
  に割る。これをやっておくとAvalonia移行時にロジックを触らずに済む。
- **Behaviour の抽象をボタン用とスライダー用に分ける**。
  現状の `BehaviourBase` は `OnButtonPressed` / `OnButtonReleased` しか持たず、
  連続値を扱えない。共通部分 (名前・シリアライズ・設定UI) を基底に残し、
  - `ButtonBehaviour` : `OnPressed()` / `OnReleased()`
  - `SliderBehaviour` : `OnAbsolute(byte value)` / `OnDelta(sbyte delta)`
  に分岐させる。**Phase 4 のデータ/UI分離と同時にやる**こと。
  後から入れると Behaviour 階層とシリアライズの両方を作り直すことになる。
- 多態シリアライズは型判別子(`$type` 相当)を持たせる。`Behaviours/Registry.cs` を
  「種別名 → 型」の実レジストリとして生かす（現状は登録内容が誤っていて未呼び出し）。

## 使わないと決めたもの
- TCPソケット通信（`Networking/Server.cs`, `Phone/Client.cs`, `MainPage.ConnectTo` 一式）
- Wi-Fi Direct（`WiFiDirectManager.cs`, `Platforms/Android/Networking/`, `DeviceListFragment.cs`）
- `Server2StSocket.cs` / `ConnectionSetting.cs`（中身の無い残骸）
- **OSレベルのBLEペアリング / ボンディング**（以前試して安定しなかったため。アプリ層で代替する）

## 既存コードの扱い
| 対象 | 扱い |
|---|---|
| `Native/KeyboardHook.cs`, `Native/WinAPI.cs` | **維持**。ほぼそのまま使える |
| `MainWindow.xaml(.cs)` | 維持しつつ整理。デバイス選択が機能していない・ダミー`"Sample"`追加・`Window_KeyDown`のデバッグ残骸を除去。`ButtonCountX/Y` 定数をやめてグリッドを動的生成に |
| `Behaviours/*` | データ/UI分離のうえ再構成。`InputHotKey`の連打タイマーとキー合成ロジックは流用 |
| `DeviceProperty.cs` | 永続化モデルとして再定義。`PubKeyXML`/`PrivateKeyXML` を削除し、固定長配列 `[6,20]` を可変長リスト+グリッドサイズへ |
| `AddDevice.xaml(.cs)` | ✅ Phase 5b で作り直し済み。QRの中身をECDH公開鍵+BLEアドレスに変え、6桁確認コードの表示を追加 |
| `Networking/*` | **全削除**し、`Ble/` として作り直し |
| `Phone/BLEServer.cs`, `Phone/Client.cs` | **削除** |
| `Phone/MainPage.xaml.cs` | ボタン押下→BLE送信を新規実装。TCP関連とコメントアウトの塊を除去 |
| `Phone/QRReading.xaml(.cs)` | 作り直し。ペアリングのOOBチャネルとして使う。デバッグモード（スキャン内容のトースト表示とURL自動オープン）は削除 |
| Camera.MAUI | **廃止**し `ZXing.Net.Maui.Controls` へ乗り換え（Phase 5b の実機検証で判明、下記参照） |
| `SettingPage.xaml.cs` の Host2IP / IP2Host | 削除（TCP時代のデバッグ用） |
| 文字化けした日本語リテラル | UTF-8で修復（`SettingPage.xaml.cs`, `QRReading.xaml.cs`） |

## 既知の制約（カメラ / QR読み取り）
Phase 5b の実機検証で **Camera.MAUI 1.5.1 では QR を読めない**ことが判明した。

- **バーコードのデコーダが同梱されていない。** `CameraView.BarCodeDecoder` の既定値は
  `null` で、`DecodeBarcode` は先頭で `null` を見て即 return する。
  つまり `BarCodeDetectionEnabled="True"` にしても `BarcodeDetected` は一度も発火しない。
  実機ログでもカメラが23秒間ストリーミングして検出ゼロだった。
  使うには `IBarcodeDecoder` を自前で実装して差し込む必要がある。
- **カメラ稼働中にページを離れるとプロセスごと落ちる。**
  `CameraDeviceExecutor` の `RejectedExecutionException` から SIGSEGV になる。
  ページの `Disappearing` でカメラを止めていなかったのが直接の原因だが、
  ライブラリ側もカメラのコールバックからビューを触って
  `CalledFromWrongThreadException` を出しており、素性がよくない。
- net8 までのアセットしか無く、net10 では net8.0-android34.0 を流用することになる。

→ **`ZXing.Net.Maui.Controls` 0.7.2 に乗り換えた。**
  `net10.0-android36.0` / `net10.0-ios26.0` のアセットを持ち、
  デコーダ (`ZXingBarcodeReader`) が `UseBarcodeReader()` で DI 登録される。
  カメラは CameraX が管理するので、離脱時は `IsDetecting = false` だけでよい。

- **解析フレームは 640x480 固定** (`CameraManager.ScreenSize` がハードコード)。
  設定で変えられない。ペアリング QR は 106 文字あってそれなりに密なので、
  読めない場合はまず画面いっぱいに QR を写す。それでも駄目なら QR の中身を
  短くする（公開鍵の圧縮点形式など）ことを検討する。

## 既知の制約（BLE）
- **MTU**: 既定23バイト。接続後に247を要求する。iOSは自動で185程度。
- **レイテンシ**: connection intervalに律速される。Androidは接続優先度をHighにして7.5〜15msを狙う。
  **目標: ボタン押下からPCのキー入力まで end-to-end 50ms以下。**
- **Windows側**: アプリが起動している間しかアドバタイズできない（常駐前提なので問題なし）。
- **MTU**: 247 を要求したところ実測で 517 が取れた (Pixel 7a / Android 17)。
  ただし端末依存なので、要求値が通らない前提のフラグメント処理は残す。
- **異常終了まわり (実測で判明)**
  - **Windows の購読検知は当てにならない**。スマホが異常終了しても
    `SubscribedClientsChanged` が 0 にならず、再購読でも発火しない。
    → レイアウト送信は購読検知ではなく、スマホからの明示要求 (Control `0x05`) で行う
  - **PC 側アプリを強制終了しても、スマホは切断を検知できない**。Windows は OS レベルの
    LE リンクを維持し、Control は WriteWithoutResponse なので送信失敗も表に出ない。
    → スマホは 5 秒ごとに Info を読んで生存確認する。Info は `StaticValue` にしては
      **いけない** (Windows のスタックが代わりに応答してしまい生存確認にならない)
  - **強制終了後、Windows は古い GATT 登録を約1分保持する**。その間スマホからは
    サービスが見えるのに応答が返らない。死んだプロセスからは後始末できないので、
    両側でその旨を伝えるしかない (PC は前回の異常終了をマーカーで検知して警告する)
  - **多重起動は必ず防ぐこと**。同じ Service UUID の GATT サーバが2つ登録されると
    スマホがどちらに繋がるか不定になる。グローバルキーフックの二重掛けや
    config.json の書き込み競合も起きる。名前付き Mutex で防いでいる
  - Android の GATT サービスキャッシュが古いと、接続もサービス取得も成功しているように
    見えて読み書きだけが通らない。接続直後に Info を読んで疎通を確認し、
    駄目なら `BluetoothGatt.refresh()` (非公開API・リフレクション) でキャッシュを捨てて再試行する
- **`AdvertisementStatus` は当てにならない (Phase 2a で判明)**: 正常にアドバタイズされ
  実機から接続できている状態でも `Created` のままで、`Started` にならない。
  **この値を健全性チェックに使ってはいけない**（`Started` を待つと永久に進まない）。
  `Aborted` は失敗として扱ってよい。
- **アドバタイズ枠の奪い合い (Phase 2a で判明)**: Google クイック共有 (`nearby_share`) や
  スマートフォン連携 (`PhoneExperienceHost` / `CrossDevice*`) が常時 BLE アドバタイズを
  張っていると、アダプタの枠が埋まって `ResourceInUse` → `Aborted` になる。
  **実運用でも起こりうる問題**なので、アドバタイズ失敗をユーザーに伝えて
  対処を促す導線が要る。要検討。
- **OSペアリングは要求しない**ため、Windows/Android/iOSのいずれでもペアリングダイアログは出ない。
  代わりにアプリ層のセッションが確立するまでControlを受け付けない設計で担保する。
- **iOS側**: バックグラウンドでのCentral動作に制限あり。画面表示中の利用を前提とする。
- **Android 12+**: `BLUETOOTH_SCAN` / `BLUETOOTH_CONNECT` が必要。
  `BLUETOOTH_SCAN` に `neverForLocation` を付けないと位置情報権限まで要求される。
  現行 `AndroidManifest.xml` には一切書かれていないので追加する。`targetSdkVersion 31` も引き上げる。

## 実装フェーズ
リスクの高いものを先に潰す順序にする。

- **Phase 0 — 掃除** ✅ 完了
  TCP / Wi-Fi Direct / 既存BLEコードを削除。文字化け修復。READMEを書く。
  「動くものが減る」フェーズだが、この後の判断が全部楽になる。
- **Phase 1 — PCを .NET 10 + WPF へ移行** ✅ 完了
  csprojをSDK形式に。TFMは `net10.0-windows10.0.22621.0`（WinRTのGATTサーバAPIに到達するため）。
  `Microsoft.Windows.SDK.Contracts` は不要になったので削除。
  UIは書き換えずフレームワークだけ載せ替えた。ModernWpfUI / Hardcodet.NotifyIcon.Wpf は維持。
  あわせてスマホ側も net9.0 から net10.0 へ更新し、対象外の maccatalyst / tizen /
  windows ヘッドを削除した。
- **Phase 2a — BLE疎通スパイク: PC側（最重要マイルストーン）** ✅ 完了
  捨てて良い最小構成（PC: コンソールアプリ / スマホ: ボタン1個の画面）で
  **PC=GATTサーバ / スマホ=Central** を通す。認証なし・平文・ボタン1種だけ。
  ここで `GattServiceProvider` が期待どおり動くかを先に確かめる。ダメなら方針を見直す。
  Protection Levelは `Plain` で、OSペアリングは要求しない（以前つまずいた箇所を踏まない）。
  `spike/BleServerSpike/` に実装。nRF Connect + Pixel 7a で疎通を確認済み。
  Control への Write が届き、State の Notify が実機に届いた。
  **GATT ロールの向き (PC = Peripheral) が確定した。**
- **Phase 2b — BLE疎通スパイク: スマホ側** ✅ 完了
  Plugin.BLE を Central として `Phone/Ble/` に実装。Pixel 7a (Android 17) で end-to-end 確認済み。
  ボタン押下が `WriteWithoutResponse` で PC に届き、State の Notify がスマホに届く。
  MTU は 517 が取れた。送信のレイテンシ実測は 8〜31ms で目標 (50ms) 内。
- **Phase 3 — 本体への統合** ✅ 完了
  スパイクの GATT サーバを `CustomRemoteKey/Ble/` に移植し、MainWindow に統合した。
  Control の profile/buttonId で Behaviour を引いて発火する。
  押しっぱなし防止ウォッチドッグ (2秒) も実装・実機確認済み。
  Info はプロファイル数とグリッドサイズを返し、スマホ側は決め打ちしない。
- **Phase 4 — Behaviour分離 + 設定の永続化** ✅ 完了
  データ/UI分離、`Registry` の正常化、config.jsonの読み書き。
  **スライダーを含めたモデル** (`profiles[] -> { cols, rows, buttons[], sliders[] }`) と
  `ButtonBehaviour` / `SliderBehaviour` の分岐もここで入れる。動作の実装は Phase 6。
- **Phase 5 — アプリ層のペアリングと暗号通信**
  QRによるECDHペアリング → `PairingKey` の保存 → セッション確立 → AES-GCMでControl/Stateを保護。
  `AddDevice` UIの作り直し、デバイス一覧・選択の修正。
  Phase 2〜3で平文のまま通しておいた経路に、ここでセキュアチャネルを差し込む形にする。
  - **5a — 暗号プリミティブ** ✅ 完了。実機で `AesGcm` が使えることを確認 (上記)。
  - **5b — ペアリング** ✅ 完了 (**実機でペアリング成立を確認**)。
    QR (公開鍵 + BLEアドレス) → Auth `0x01`/`0x02` →
    双方で `PairingKey` 導出 → 6桁コードの目視確認 → PC は config.json、
    スマホは `SecureStorage` へ保存。QRのアドレスを使ったアドレス直結も併せて入れた
    (失敗したら従来のスキャンに落ちる)。
    未ペアリングのプレースホルダを昇格させる作りにしたので、
    ペアリング前に設定していたボタン (音量アップ/スクショ/ミュート/Paste 等) は保持された。
  - **5c — セッション確立** ✅ 完了 (**実機で確認**)。
    HELLO / CHALLENGE / CONFIRM / ACCEPT の4往復で `SessionKey` を作り、
    CONFIRM が通るまで Control を一切受け付けない。実測はやり取り全体で **約200ms**、
    接続完了までの体感は 5b と変わらない。
    実機で確認したこと:
    - 正しい鍵 → セッション確立 → レイアウト受信 → ボタン送信 (7〜30ms) まで通る
    - `PairingKey` を **1ビットだけ** 変えた PC では CONFIRM が `0x07 0x04` で拒否され、
      スマホは「接続済み (未認証)」表示のまま。その状態のボタン操作は
      PC 側で7件すべて破棄された (レイアウトも届かない)
    - 切断すると PC 側のセッションが破棄される
  - **5d — Control / State の暗号化** ✅ 完了 (**実機で確認**)。
    AES-GCM、nonce = 方向タグ4B + カウンタ8B、`[counter][ciphertext][tag]`。
    実機で確認したこと:
    - 接続 → レイアウト18フレーム受信 → ボタン送信 (5〜36ms) まで、復号失敗 0 件。
      長押し (キープアライブ再送) と release の二重送信も全て通る
    - **スマホを一時的に改造して同じフレームを2回送らせたところ、
      2通目はすべて `巻き戻った Control を破棄しました (counter=N, 直前=N)` で拒否された**
      (検証後に改造は戻し、クリーンなビルドで再確認済み)
    - 切断→再接続でセッション鍵とカウンタが両方 0 から張り直される
    突き合わせ (両側の実コードを直接リンク) も39項目まで拡張して通した。
    フレームの全バイトを1ビットずつ反転させる改竄検出も含む。
  - **5e — 複数PCの登録とデバイス一覧UI** ✅ 完了 (**実機で確認**)。
    スマホは複数の PC を覚え、設定画面の一覧から相手を選べる。PC 側は
    登録済みスマホの削除ができる。

    スマホ側の保存の形:
    - `crk.pc.list` (Preferences) に `{id, name, address}` の配列を JSON で持つ。
      **トリミングで消えないようソース生成の `JsonSerializerContext` を使う。**
    - `crk.pc.selected` (Preferences) につなぐ相手のアドレス。
      未選択でも登録が1台だけならそれを使う (選び忘れで繋がらなくなるのを防ぐ)。
    - `PairingKey` は従来どおり `SecureStorage` の `crk.pairingKey.<アドレス>`。
      **一覧の形が変わっても鍵の置き場所は変えていない**ので、
      1台だけ覚えていた頃の登録はそのまま引き継げる。
    - 起動時に旧キー (`crk.pc.address` など) を見つけたら一覧へ移して消す。

    PC 側:
    - デバイスメニューに「登録の削除」を足した。**削除は `RevokeSessions` で
      その場でセッションを打ち切る。** 認証は接続時に一度きりなので、
      打ち切らないと繋ぎっぱなしのスマホが操作を続けられてしまう。
    - メニューはボタンを押すたびに組み直す。項目の Click ハンドラの中から
      組み直すと、自分が乗っているコレクションを消すことになるため。
    - 設定は「1台以上ある」前提なので、最後の1台を消したらプレースホルダを置く。

    実機で確認したこと:
    - 1台だけ覚えていた頃の登録が一覧へ移り、**鍵もそのまま使えて接続・認証・
      ボタン送信まで通った** (再ペアリング不要)
    - PC 側で削除すると、**繋ぎっぱなしのスマホのセッションがその場で打ち切られ**、
      以降のボタンは「未認証の接続からの Control を破棄しました」で捨てられる
    - 削除した PC につなぎ直すと `0x07 0x01` (知らないデバイスID) が返り、
      スマホは「ペアリングし直してください」と表示する
    - スマホ側の削除は確認ダイアログのキャンセルまで確認 (実際に消すと
      QR の読み直しが要るため、削除の実行は未検証)
    - **PC を2台登録しての切り替えは未検証** (PC が1台しか無いため)
- **Phase 6 — レイアウト同期・グリッドサイズ可変・スライダー**
  State CharacteristicでPC→スマホへグリッドサイズ・ボタン名・スライダー定義を配信。
  プロファイル切り替えの双方向同期。PC側に構成の変更UIを付ける。
  スライダーの動作 (音量・スクロール等) と送信レート制限の実装もここ。
  **細かい要件は着手前に確定させた。上の「Phase 6 の仕様」を参照。**
  - **6a — レイアウト同期** ✅ 完了 (**実機で確認**)。
    スマホが `0x10` の cols/rows でグリッドを組み直す。
    PC は `GattSession.MaxPduSize` を見てラベル長を決める。

    **列数は丸めない。** `buttonId = row*cols+col` なので、PC と違う列数で組むと
    押したボタンと違うキーが発火する。範囲を守るのは PC 側 (`ProfileConfig.EnsureSize`)
    に一本化し、スマホは行だけ切る (行を切っても id の対応は変わらない)。
    (6b で `LargeGrid` を入れる際、スマホ側の上限は `cols × rows ≤ 256` の
     天井だけにする。上の「上限を守る役割を分ける」を参照)

    **グリッドを組み直す前に、押下中のボタンを全て release する。**
    組み直すとボタンの実体ごと消えて `Released` が飛ばず、PC 側でキーが
    押しっぱなしになるため。逆に、組み直した直後に指を離した位置へ
    **新しく生えたボタン**が `Released` を上げてくることがあるので、
    押した記録が無いボタンの release は送らない
    (送ると、別の指が押している同じIDのボタンを横から離してしまう)。

    実機で確認したこと:
    - 6面すべてが設定どおりに組み直された
      (4x5 / 3x3 / 6x8=48ボタン / 2x2 / 4x5ラベル無)
    - 設定に 9x9 を書いても **PC 側が 6x8 に丸めて送る** (`1004060800`)
    - `buttonId` の対応が列数によらず正しい。3x3 の C2 → 5、A3 → 6、
      6x8 の 20番 → 20、47番 → 47
    - `MTU=517` を PC が読めている (スマホ側の実測値と一致)。ラベル予算 64B
    - 押しっぱなしのままグリッドを組み直すと、押していた分だけ release が飛ぶ
      (adb では2本指が作れないので、一時的に改造して組み直しを起こして確認。
       検証後に改造は戻し、クリーンなビルドで再確認済み)
    - ラベル送信は 32 フレーム、復号失敗 0 / 破棄 0 / 切り詰め 0
    - ボタン押下から OS のキー入力まで通る (Notepad に "123" が入力された)。
      レイテンシ 4.6〜21.5ms、長押しのキープアライブも動作
  - **6b — グリッドサイズ可変** PC に変更 UI。ボタンを座標保持へ移行 (schema v2)。
    上限 8×8。デバイス設定の「タブレットモード」(`LargeGrid`) で 10×10 まで解禁。
    **`LargeGrid` は 6b より前には入れない。** 座標保持が入る前に上限を下げると
    はみ出した割り当てが `RemoveRange` で消えるため、OFF に戻した瞬間に失われる。
    座標保持と同時に入れて初めて OFF/ON の往復が安全になる。
  - **6c — スライダーのプロトコルと UI** `0x16`/`0x15`/`0x03`/`0x04` とスマホ側の表示。
  - **6d — スライダーの動作** 音量 (絶対) / スクロール (相対) とレート制限。
  - **6e — プロファイルの双方向同期** `0x13`。
- **Phase 7 — Behaviour拡充**
  `PlaySound` の実装（設定UI＋実再生）。以降アプリ起動などを追加。
- **Phase 8 — Avalonia移行**
  BLEとロジックが安定してからUIを載せ替える。
- **Phase 9 — iOS動作確認**

## 未決事項
- ~~スライダーの割り当て先~~ **確定** (「Phase 6 の仕様」参照)。
  1プロファイルあたり 0〜2 本、ボタンの下に横置き。6d で実装するのは
  音量 (絶対) とスクロール (相対) の 2 つ。他の割り当て先は `SliderBehaviour` を
  足すだけで済むので Phase 7 以降に回す。
- ~~ボタン数可変まわり~~ **確定** (「Phase 6 の仕様」参照)。
  列 1〜8 / 行 1〜8 でプロファイルごとに可変。割り当ては座標で保持し、
  グリッドの外に出ても消さない。デバイス設定の「タブレットモード」で 10×10 まで
  解禁できる。プロファイル数 (6面) は当面固定のまま。
- PCが複数スマホの同時接続を許すか。当面は1台のみで良いか。
  (Phase 5c/5d でセッションと暗号化を接続ごとに持つ形にしたので、
   プロトコル上は複数台でも破綻しない。PC 側 UI が1台前提なだけ)
- スマホ側のボタン表示をテキストのみにするか、アイコン/色まで同期するか。
- 既知のPCへの自動再接続をどこまでやるか（アプリ起動時に自動でつなぐか）。
  **未実装。** 現状は毎回「接続」を押す。ただし QR のアドレスで直結するので
  スキャンが要らず、接続完了まで1秒足らずで済む。
- Avalonia移行時の ModernWpfUI / Hardcodet.NotifyIcon.Wpf の代替選定。
