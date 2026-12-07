using System;
using System.Collections.Generic;

namespace CustomRemoteKey.Model
{
    /// <summary>
    /// ペアリングが成立したデバイスを設定のどこに入れるかを決める。
    /// UI と BLE から切り離してあるのは、回帰テストから直接確かめるため。
    /// </summary>
    internal static class PairingRegistration
    {
        /// <summary>
        /// ペアリングの結果を <paramref name="config"/> に書き込み、登録先を返す。
        ///
        /// <paramref name="replaceDeviceId"/> を渡すと、そのペアリング済みデバイスの鍵と ID だけを
        /// 差し替え、プロファイル (ボタン・スライダーの設定) はそのまま引き継ぐ。
        /// 旧方式 (ECDH のみ) の鍵を耐量子の鍵へ移すのが主な用途で、置き換えた時点で旧い鍵は
        /// 設定から消える。<paramref name="retiredDeviceId"/> に旧い ID を返すので、
        /// 呼び出し側はその ID の接続を打ち切り、押しっぱなしを離すこと。
        ///
        /// 置き換え先が見つからない (確認中に削除された) ときは新しいデバイスとして足す。
        /// 置き換えを指定しないときは従来どおりで、未ペアリングのプレースホルダが
        /// 1 台だけ残っていればそれを昇格させ、そうでなければ新しく足す。
        /// </summary>
        public static DeviceConfig Apply(
            AppConfig config, Guid id, string name, string bleAddress, string pairingKey,
            Guid? replaceDeviceId, out Guid? retiredDeviceId)
        {
            retiredDeviceId = null;
            DeviceConfig target = null;

            if (replaceDeviceId.HasValue)
            {
                target = Find(config.Devices, replaceDeviceId.Value);

                // 未ペアリングの項目は「置き換え」の対象にしない (選択肢にも出していない)
                if (target != null && string.IsNullOrEmpty(target.PairingKey)) target = null;
                if (target != null && target.Id != id) retiredDeviceId = target.Id;
            }

            if (target == null && config.Devices.Count == 1 && string.IsNullOrEmpty(config.Devices[0].PairingKey))
                target = config.Devices[0];

            if (target == null)
            {
                target = DeviceConfig.CreateDefault(name);
                config.Devices.Add(target);
            }

            target.Id = id;
            target.Name = name;
            target.BleAddress = bleAddress;
            target.PairingKey = pairingKey;
            target.PairingVersion = DeviceConfig.HybridPairingVersion;
            return target;
        }

        static DeviceConfig Find(List<DeviceConfig> devices, Guid id)
        {
            foreach (var device in devices)
            {
                if (device.Id == id) return device;
            }
            return null;
        }
    }
}
