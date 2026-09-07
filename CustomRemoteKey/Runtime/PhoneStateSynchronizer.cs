using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CustomRemoteKey.Ble;
using CustomRemoteKey.Behaviours;
using CustomRemoteKey.Model;

namespace CustomRemoteKey.Runtime;

/// <summary>
/// PCの設定と音量を、指定した端末へ同期する。設定の参照と音量取得はUIスレッドで行う。
/// フレームを組み立ててから送信するため、送信待ちの間にUIを参照しない。
/// </summary>
internal sealed class PhoneStateSynchronizer
{
    readonly IPhoneStateTransport transport;
    readonly Func<Guid, DeviceConfig> findDevice;
    readonly Func<float?> readVolume;
    readonly Dictionary<Guid, int> lastVolumeSent = new();

    internal PhoneStateSynchronizer(IPhoneStateTransport transport,
        Func<Guid, DeviceConfig> findDevice, Func<float?> readVolume)
    {
        this.transport = transport;
        this.findDevice = findDevice;
        this.readVolume = readVolume;
    }

    internal void ObserveAbsoluteSlider(Guid deviceId, byte value) => lastVolumeSent[deviceId] = value;

    internal Task SendLayoutAsync(Guid deviceId, int onlyProfile = -1) =>
        SendLayoutAsync(BuildLayoutFrames(deviceId, onlyProfile), deviceId);

    internal void InvalidateVolume(Guid deviceId) => lastVolumeSent.Remove(deviceId);

    internal async Task SendProfileAsync(Guid deviceId, int profile)
    {
        await transport.NotifyStateAsync(CrkProtocol.ProfileChanged(profile), deviceId);
        // 面を組み直すとツマミも初期化される。音量が同じでも次のtickで送り直す。
        InvalidateVolume(deviceId);
    }

    internal Task SendLabelAsync(Guid deviceId, int profile, int buttonId)
    {
        var device = findDevice(deviceId);
        if (device == null || profile < 0 || profile >= device.Profiles.Count) return Task.CompletedTask;
        string label = device.Profiles[profile].Find(buttonId)?.Label ?? "";
        var frame = CrkProtocol.ButtonLabel(profile, buttonId, label, LabelBudget(deviceId), out bool truncated);
        Console.WriteLine("ラベル送信 {0}/{1}: {2}{3}", profile, buttonId, label, truncated ? " (切り詰め)" : "");
        return transport.NotifyStateAsync(frame, deviceId);
    }

    internal Task SendSliderDefinitionAsync(Guid deviceId, int profile, int sliderId)
    {
        var device = findDevice(deviceId);
        if (device == null || profile < 0 || profile >= device.Profiles.Count) return Task.CompletedTask;
        var definition = device.Profiles[profile].SliderAt(sliderId);
        if (definition == null) return Task.CompletedTask;
        var frame = CrkProtocol.SliderDef(profile, sliderId, (byte)definition.Mode,
            definition.Label ?? "", LabelBudget(deviceId), out bool truncated);
        Console.WriteLine("スライダー定義を送信 {0}/{1}: {2}{3}", profile, sliderId,
            definition.Label, truncated ? " (切り詰め)" : "");
        return transport.NotifyStateAsync(frame, deviceId);
    }
    internal List<byte[]> BuildLayoutFrames(Guid target, int onlyProfile = -1)
    {
        var frames = new List<byte[]>();

        var device = findDevice(target);
        if (device == null)
        {
            Console.WriteLine("レイアウトの送り先が未登録です: {0}", target);
            return frames;
        }

        int budget = LabelBudget(target);

        for (int p = 0; p < device.Profiles.Count; p++)
        {
            if (onlyProfile >= 0 && p != onlyProfile) continue;

            var profile = device.Profiles[p];
            frames.Add(CrkProtocol.LayoutBegin(p, profile.Cols, profile.Rows, profile.SliderCount));

            // グリッドの中だけを送る。外に出たボタンは設定には残っているが、
            // スマホには存在しないので送っても貼る先が無い。
            for (int id = 0; id < profile.ButtonCount; id++)
            {
                string label = profile.Find(id)?.Label;
                if (string.IsNullOrEmpty(label)) continue;

                bool truncated;
                frames.Add(CrkProtocol.ButtonLabel(p, id, label, budget, out truncated));
                if (truncated)
                    Console.WriteLine("ラベルを {0} バイトに切り詰めました: {1}/{2} \"{3}\"",
                                      Math.Max(budget, 0), p, id, label);
            }

            for (int id = 0; id < profile.SliderCount && id < profile.Sliders.Count; id++)
            {
                var def = profile.Sliders[id];
                bool sliderTruncated;
                frames.Add(CrkProtocol.SliderDef(p, id, (byte)def.Mode, def.Label ?? "",
                                                 budget, out sliderTruncated));
                if (sliderTruncated)
                    Console.WriteLine("スライダーのラベルを切り詰めました: {0}/{1} \"{2}\"",
                                      p, id, def.Label);
            }

            frames.Add(CrkProtocol.LayoutEnd(p));

            // Phase 6e: 音量の現在値をレイアウトの後ろに繋げる。
            //
            // **ポーリングの初回に任せてはいけない。** 認証の直後に tick が
            // 来ると、スマホがまだスライダーを組んでいない時点で 0x15 が着き、
            // 捨てられる。その後は「変化していない」ので二度と送られず、
            // ツマミが実際の音量とずれたまま残る (実機で確認)。
            //
            // ここに混ぜれば LayoutEnd の後ろに並ぶので、スマホが
            // スライダーを組み終わってから届くことが順番として保証される。
            AppendVolumeFrames(frames, device, p);
        }
        return frames;
    }

    void AppendVolumeFrames(List<byte[]> frames, DeviceConfig device, int profileIndex)
    {
        var profile = device.Profiles[profileIndex];

        byte? value = null;
        for (int sliderId = 0; sliderId < profile.SliderCount; sliderId++)
        {
            var def = profile.SliderAt(sliderId);
            if (def?.Behaviour is not VolumeSliderBehaviour) continue;
            if (def.Mode != SliderMode.Absolute) continue;

            if (value == null)
            {
                float? level = readVolume();
                if (level == null) return;
                value = (byte)Math.Clamp((int)Math.Round(level.Value * 255f), 0, 255);
            }

            frames.Add(CrkProtocol.SliderValue(profileIndex, sliderId, value.Value));
        }

        // 送ったことにしておく。次の tick で同じ値をもう一度送らないため。
        if (value != null) lastVolumeSent[device.Id] = value.Value;
    }

    int LabelBudget(Guid target)
    {
        int pdu = transport.PduSizeFor(target);
        if (pdu <= 0) return CrkProtocol.MaxLabelBytes;

        int budget = CrkProtocol.LabelBudget(pdu);
        if (budget < CrkProtocol.MaxLabelBytes)
            Console.WriteLine(
                "MTU が小さいためラベルを {0} バイトに制限します (MaxPduSize={1}, 必要={2})",
                Math.Max(budget, 0), pdu, CrkProtocol.PduForFullLabel);
        return budget;
    }

    private async Task SendLayoutAsync(List<byte[]> frames, Guid target)
    {
        if (frames.Count == 0) return;
        string targetName = findDevice(target)?.Name ?? target.ToString();

        foreach (var frame in frames)
            await transport.NotifyStateAsync(frame, target);

        Console.WriteLine("レイアウトを送信しました ({0} フレーム, 宛先 {1})",
            frames.Count, targetName);
    }

    internal void PollVolume()
    {
        var connected = transport.AuthenticatedDeviceIds();

        // 切れた相手の履歴は捨てる。次に繋いだとき送り直すため。
        foreach (var stale in lastVolumeSent.Keys.Where(id => !connected.Contains(id)).ToList())
            lastVolumeSent.Remove(stale);

        if (connected.Count == 0) return;

        float? level = readVolume();
        if (level == null) return;

        byte value = (byte)Math.Clamp((int)Math.Round(level.Value * 255f), 0, 255);

        foreach (var id in connected)
        {
            // **1 ステップ以下の差では送らない。** 0.0〜1.0 を 255 段に
            // 丸めている以上、往復するだけで 1 ずれることがあり、
            // 送り返すとツマミが小刻みに震える。
            int previous;
            if (lastVolumeSent.TryGetValue(id, out previous) && Math.Abs(value - previous) <= 1)
                continue;

            var device = findDevice(id);
            if (device == null) continue;

            int profileIndex = device.ActiveProfile;
            if (profileIndex < 0 || profileIndex >= device.Profiles.Count) continue;
            var profile = device.Profiles[profileIndex];

            bool sent = false;
            for (int sliderId = 0; sliderId < profile.SliderCount; sliderId++)
            {
                var def = profile.SliderAt(sliderId);

                // 現在値を返すのは絶対値スライダーだけ。相対値のツマミは
                // 常に中央へ戻るので、値を送る先が無い。
                if (def?.Behaviour is not VolumeSliderBehaviour) continue;
                if (def.Mode != SliderMode.Absolute) continue;

                _ = transport.NotifyStateAsync(
                    CrkProtocol.SliderValue(profileIndex, sliderId, value), id);
                sent = true;
            }

            if (sent)
            {
                lastVolumeSent[id] = value;
                Console.WriteLine("音量の現在値を送信: {0} -> {1}", value, device.Name);
            }
        }
    }
}
