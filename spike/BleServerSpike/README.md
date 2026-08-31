# BLE GATT サーバ疎通スパイク (Phase 2a)

**捨てて良いコード。** Phase 3 で本体に取り込んだら削除する。

Goal.md で唯一未検証だった前提「Windows が `GattServiceProvider` で Peripheral
(GATT サーバ) になれるか」を確かめるためだけの最小構成。
認証なし・平文・Protection Level は全て `Plain`（OS ペアリングは要求しない）。

## 実行

```sh
dotnet run --project spike/BleServerSpike            # 対話モード
dotnet run --project spike/BleServerSpike -- --seconds 30   # 30秒で自動終了
dotnet run --project spike/BleServerSpike -- --matrix       # アドバタイズ設定の切り分け
dotnet run --project spike/BleServerSpike -- --publisher    # 素のアドバタイズのみ試す
```

対話モードのキー操作:

- `n` — State characteristic へテスト通知を送る
- `q` / Enter — 終了

## 事前準備: BLE アドバタイズを奪い合うアプリを止める

`nearby_share`（Google クイック共有）や スマートフォン連携 が常時 BLE
アドバタイズを張っていると、アダプタのアドバタイズ枠が埋まって
`ResourceInUse` → `Aborted` になる。検証中は止めておく。

```powershell
# 停止
Get-Process nearby_share,PhoneExperienceHost,CrossDeviceService,CrossDeviceResume `
  -ErrorAction SilentlyContinue | Stop-Process -Force

# 復帰 (Windows 標準の3つはオンデマンド起動なので放置でよい)
Start-Process "C:\Program Files\Google\NearbyShare\nearby_share.exe"
```

## 検証手順（実機が必要）

エミュレータには無線が無いので実機でしか確認できない。
アプリを作らずに汎用 BLE スキャナで確かめられる。

1. スマホに **nRF Connect for Mobile**（Nordic 製、無料）を入れる
2. 上記のとおり競合アプリを止めて、スパイクを起動する
3. nRF Connect でスキャンし、Service UUID `074a67bf-...` を持つデバイスを探す
   - **アドバタイズにデバイス名は載らない**（下記「わかったこと」参照）。
     名前ではなく UUID でフィルタすること
4. 接続し、サービス配下に 4 つの characteristic が見えることを確認する
   | 役割 | UUID 先頭 | 期待する動作 |
   |---|---|---|
   | Auth | `0985bbbe` | 適当な値を Write → コンソールに 16 進で出る |
   | Control | `abd9d14b` | `01 00 05 01` を Write → 「opcode=0x01(ボタン) profile=0 buttonId=5 state=press」と出る |
   | State | `efb7067d` | Notify を有効化 → コンソールに購読数が出る。`n` キーで通知が届く |
   | Info | `49f804bc` | Read → `01 06 04 05 04 05 ...` + PC 名 が返る |

Control の Write が届き、State の Notify がスマホ側に届けば **Phase 2a は成功**。
GATT ロールの向き（PC = Peripheral）が確定し、Phase 2b（Plugin.BLE の Central 実装）へ進める。

## わかったこと

- `IsPeripheralRoleSupported` = **True**（Realtek Bluetooth Adapter）。
  サービスと 4 つの characteristic の作成も成功する
- **`IsConnectable=true` かつ `IsDiscoverable=true` にすると必ず `Aborted` になる。**
  フラグ(3) + 128bit UUID(18) = 21 バイトに加えてデバイス名
  （`DESKTOP-MKR0S8D` で 15 バイト）を載せると 31 バイトの
  アドバタイズ枠を超えるため。**`IsDiscoverable=false` で運用する**
- `GattServiceProvider` では任意のローカル名を指定できない。
  載るのは Windows の Bluetooth デバイス名だけ。
  よって **スマホ側は Service UUID でフィルタして探す**必要がある
- 競合アプリを止めないと `ResourceInUse` で `Aborted` になる
- 競合を排除し `IsDiscoverable=false` にすれば **実機から発見・接続できる**（検証済み）
- **`AdvertisementStatus` は `Created` のままでも正常にアドバタイズされている。**
  この値は健全性の判定に使えない。`Started` になるのを待つ実装をしてはいけない

## 検証結果 (2026-08-31)

nRF Connect + Pixel 7a で確認し、**Phase 2a は成功**。

- Service UUID でのスキャンで発見でき、接続できた
- Control へ `01 00 05 01` を Write → `opcode=0x01(ボタン) profile=0 buttonId=5 state=press` と解釈された
- State の Notify を購読 → 通知が実機に届き、全て `Status=Success`
- **GATT ロールの向き (PC = Peripheral) が確定**

未確認: nRF Connect の既定が WriteWithResponse だったため、
本命の **WriteWithoutResponse は未検証**。Phase 2b で確認する。
