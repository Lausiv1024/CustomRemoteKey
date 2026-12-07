using System.Text.Json;
using System.Text.Json.Serialization;

namespace Phone.Ble.Security;

/// <summary>ペアリング済みの PC 1 台分。</summary>
internal sealed class PairedPc
{
    public Guid DeviceId { get; init; }
    public string Name { get; init; }
    public string BleAddress { get; init; }
    public byte[] PairingKey { get; init; }

    /// <summary>
    /// PairingKey をどの方式のペアリングで作ったか。0 = ECDH だけ (v1)、
    /// 2 = ECDH + ML-KEM-768 のハイブリッド。PC 側の DeviceConfig.PairingVersion と同じ値。
    /// </summary>
    public int PairingVersion { get; init; }

    /// <summary>耐量子のハイブリッド方式でペアリングしたときの <see cref="PairingVersion"/>。</summary>
    public const int HybridPairingVersion = 2;
}

/// <summary>Preferences に並べて置く分。長期鍵はここに入れない。</summary>
internal sealed class StoredPc
{
    public string Id { get; set; }
    public string Name { get; set; }
    public string Address { get; set; }

    /// <summary>
    /// ペアリングの方式 (<see cref="PairedPc.PairingVersion"/>)。秘密ではないのでこちらに置く。
    /// 欄の無い古い保存内容は 0 (ECDH だけ) として読まれる。
    /// </summary>
    public int PairingVersion { get; set; }

    /// <summary>旧方式の鍵で、再ペアリングを勧めるべきか。</summary>
    [JsonIgnore]
    public bool IsLegacyPairing => PairingVersion < PairedPc.HybridPairingVersion;
}

/// <summary>
/// 反射に頼らない JSON の入り口。Release ビルドのトリミングで
/// シリアライザが消えないようにするため、ソース生成を使う。
/// </summary>
[JsonSerializable(typeof(List<StoredPc>))]
internal partial class PairingStoreJson : JsonSerializerContext
{
}

/// <summary>
/// ペアリング結果の保存先 (Phase 5e で複数台に対応)。
///
/// 長期鍵 (PairingKey) だけは <see cref="SecureStorage"/> に置く。Android では
/// KeyStore に紐づいた暗号化領域になるので、他アプリから読めない。
/// 表示名と BLE アドレスは秘密ではないので Preferences で足りる。
///
/// 一覧と「今選んでいる PC」は Preferences 側で持つ。鍵はアドレスを見て
/// SecureStorage から引く。
/// </summary>
internal static class PairingStore
{
    const string KeyList = "crk.pc.list";
    const string KeySelected = "crk.pc.selected";
    const string SecureKeyPrefix = "crk.pairingKey.";

    // Phase 5d までの 1 台だけ覚えていた頃のキー。移行にだけ使う。
    const string LegacyAddress = "crk.pc.address";
    const string LegacyName = "crk.pc.name";
    const string LegacyDeviceId = "crk.pc.deviceId";

    /// <summary>今つなぐ相手として選ばれている PC の BLE アドレス。未選択なら null。</summary>
    public static string SelectedAddress => Preferences.Default.Get(KeySelected, null as string);

    /// <summary>
    /// 登録済みの PC を鍵抜きで並べる。一覧表示用。
    /// </summary>
    public static IReadOnlyList<StoredPc> List()
    {
        MigrateLegacy();
        return ReadList();
    }

    /// <summary>
    /// 選ばれている PC を鍵込みで読む。選ばれていなければ、登録が 1 台だけなら
    /// それを返す (選び忘れで繋がらなくなるのを防ぐ)。
    /// </summary>
    public static async Task<PairedPc> LoadSelectedAsync()
    {
        var list = List();
        if (list.Count == 0) return null;

        string address = SelectedAddress;
        var target = list.FirstOrDefault(p => p.Address == address) ?? (list.Count == 1 ? list[0] : null);
        if (target is null) return null;

        return await LoadAsync(target);
    }

    /// <summary>一覧の 1 件を鍵込みにする。鍵が取り出せなければ null。</summary>
    public static async Task<PairedPc> LoadAsync(StoredPc stored)
    {
        try
        {
            string encoded = await SecureStorage.Default.GetAsync(SecureKeyPrefix + stored.Address);
            if (string.IsNullOrEmpty(encoded)) return null;

            Guid.TryParse(stored.Id, out var deviceId);
            return new PairedPc
            {
                DeviceId = deviceId,
                Name = stored.Name,
                BleAddress = stored.Address,
                PairingKey = Convert.FromBase64String(encoded),
                PairingVersion = stored.PairingVersion,
            };
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Pairing] 鍵の読み込みに失敗: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// ペアリング結果を保存し、その PC を選択状態にする。
    /// 同じアドレスが既にあれば置き換える (ペアリングし直したとき)。
    /// </summary>
    public static async Task<bool> SaveAsync(PairedPc pc)
    {
        try
        {
            await SecureStorage.Default.SetAsync(
                SecureKeyPrefix + pc.BleAddress, Convert.ToBase64String(pc.PairingKey));
        }
        catch (Exception ex)
        {
            // 端末によっては SecureStorage が使えないことがある。
            // 鍵を平文で書くくらいなら失敗させる。
            System.Diagnostics.Debug.WriteLine($"[Pairing] 保存に失敗: {ex.Message}");
            return false;
        }

        var list = ReadList().ToList();
        list.RemoveAll(p => p.Address == pc.BleAddress);
        list.Add(new StoredPc
        {
            Id = pc.DeviceId.ToString(),
            Name = pc.Name ?? "",
            Address = pc.BleAddress,
            PairingVersion = pc.PairingVersion,
        });

        WriteList(list);
        Select(pc.BleAddress);
        return true;
    }

    /// <summary>つなぐ相手を選ぶ。</summary>
    public static void Select(string bleAddress)
    {
        if (string.IsNullOrEmpty(bleAddress)) Preferences.Default.Remove(KeySelected);
        else Preferences.Default.Set(KeySelected, bleAddress);
    }

    /// <summary>登録を消す。鍵も SecureStorage から消す。</summary>
    public static void Remove(string bleAddress)
    {
        try
        {
            SecureStorage.Default.Remove(SecureKeyPrefix + bleAddress);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Pairing] 鍵の削除に失敗: {ex.Message}");
        }

        var list = ReadList().ToList();
        list.RemoveAll(p => p.Address == bleAddress);
        WriteList(list);

        // 選んでいた相手を消したら、残りが 1 台ならそれに移す。
        if (SelectedAddress == bleAddress)
            Select(list.Count == 1 ? list[0].Address : null);
    }

    static List<StoredPc> ReadList()
    {
        string json = Preferences.Default.Get(KeyList, null as string);
        if (string.IsNullOrEmpty(json)) return new List<StoredPc>();

        try
        {
            return JsonSerializer.Deserialize(json, PairingStoreJson.Default.ListStoredPc)
                   ?? new List<StoredPc>();
        }
        catch (Exception ex)
        {
            // 壊れた一覧で起動できなくなるくらいなら、空として扱う。
            // 鍵は SecureStorage 側に残るので、ペアリングし直せば復帰する。
            System.Diagnostics.Debug.WriteLine($"[Pairing] 一覧の読み込みに失敗: {ex.Message}");
            return new List<StoredPc>();
        }
    }

    static void WriteList(List<StoredPc> list)
    {
        Preferences.Default.Set(KeyList,
            JsonSerializer.Serialize(list, PairingStoreJson.Default.ListStoredPc));
    }

    /// <summary>
    /// 1 台だけ覚えていた頃の保存内容を一覧に移す。
    /// 鍵は同じ場所 (アドレス付きの SecureStorage) に入っているのでそのまま使える。
    /// </summary>
    static void MigrateLegacy()
    {
        string address = Preferences.Default.Get(LegacyAddress, null as string);
        if (string.IsNullOrEmpty(address)) return;

        var list = ReadList().ToList();
        if (!list.Any(p => p.Address == address))
        {
            list.Add(new StoredPc
            {
                Id = Preferences.Default.Get(LegacyDeviceId, ""),
                Name = Preferences.Default.Get(LegacyName, ""),
                Address = address,
            });
            WriteList(list);
        }

        if (string.IsNullOrEmpty(SelectedAddress)) Select(address);

        Preferences.Default.Remove(LegacyAddress);
        Preferences.Default.Remove(LegacyName);
        Preferences.Default.Remove(LegacyDeviceId);
        System.Diagnostics.Debug.WriteLine("[Pairing] 1 台だけの保存内容を一覧へ移しました。");
    }
}
