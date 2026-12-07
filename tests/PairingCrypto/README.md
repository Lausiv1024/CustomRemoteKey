# ペアリング (耐量子ハイブリッド) の回帰テスト

`dotnet run --project tests/PairingCrypto/PairingCrypto.csproj`

PC 側とスマホ側の `CrkCrypto` / `PairingTransfer` / `PairingQr` を両方とも直接コンパイルし、別々に書かれた両側の実装が噛み合うことを確認します。

- P-256 ECDH + ML-KEM-768 の鍵合意で、両側が同じ `PairingKey` と確認コードを得ること
- BouncyCastle の ML-KEM-768 が Windows CNG (BCL の `MLKem`) の実装と鍵生成・カプセル化・復号のすべてで一致すること (FIPS 203 準拠の確認。CNG が使えない OS では SKIP)
- Goal.md に書いた式 (HKDF の salt と info) で計算した鍵と一致すること
- 暗号文の改竄、曲線上に無い点、範囲外の ML-KEM 公開鍵、長さ違いを拒否または検出すること
- QR (`CRK2`) の作成と解析、旧形式 (`CRK1`) の拒否
- 鍵の分割転送: 各 MTU で断片が MTU-3 と 512 バイトに収まること、往復で元に戻ること、順序違い・重複・total の変化・はみ出しを拒否すること

実際の BLE 越しのペアリング (Windows の Notify の宛先指定、Android の MTU 交渉、断片の往復にかかる時間) はこのテストの対象外です。実機で確認してください。
