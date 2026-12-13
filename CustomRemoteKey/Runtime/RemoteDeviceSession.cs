using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Threading;
using CustomRemoteKey.Ble;
using CustomRemoteKey.Model;

namespace CustomRemoteKey.Runtime;

/// <summary>
/// BLEのイベントとUIスレッド上の入力・同期処理を接続し、タイマーの開始と終了を管理する。
/// 個別の画面や編集中の端末は知らない。
/// </summary>
internal sealed class RemoteDeviceSession
{
    readonly BlePeripheral ble;
    readonly RemoteInputController input;
    readonly PhoneStateSynchronizer synchronization;
    readonly DispatcherTimer watchdog = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly DispatcherTimer volumePoll = new() { Interval = TimeSpan.FromMilliseconds(500) };
    bool stopped;

    internal RemoteDeviceSession(BlePeripheral ble, RemoteInputController input,
        PhoneStateSynchronizer synchronization, Func<Guid, byte[]> resolvePairingKey)
    {
        this.ble = ble;
        this.input = input;
        this.synchronization = synchronization;
        ble.SetPairingKeyResolver(resolvePairingKey);
        ble.Log += OnLog;
        ble.ButtonEvent += OnButton;
        ble.SliderEvent += OnSlider;
        ble.ProfileChangeRequested += OnProfile;
        // 購読イベントは認証より前にも届くため使わない。認証後の明示的な要求にだけ応答する。
        ble.LayoutRequested += OnLayoutRequested;
        ble.SessionEstablished += OnSessionEstablished;
        input.VolumeAdjusted += OnVolumeAdjusted;
        input.ProfileChanged += OnActiveProfileChanged;
        watchdog.Tick += OnWatchdog;
        volumePoll.Tick += OnVolumePoll;
    }

    internal async Task StartAsync()
    {
        watchdog.Start();
        volumePoll.Start();
        await ble.StartAsync(BuildInfoPayload());
        // 起動待ち中に終了を要求された場合も、広告を残さない。
        if (stopped) ble.Stop();
    }

    internal void Stop()
    {
        if (stopped) return;
        stopped = true;
        watchdog.Stop();
        volumePoll.Stop();
        input.ReleaseAll();
        ble.Log -= OnLog;
        ble.ButtonEvent -= OnButton;
        ble.SliderEvent -= OnSlider;
        ble.ProfileChangeRequested -= OnProfile;
        ble.LayoutRequested -= OnLayoutRequested;
        ble.SessionEstablished -= OnSessionEstablished;
        input.VolumeAdjusted -= OnVolumeAdjusted;
        input.ProfileChanged -= OnActiveProfileChanged;
        ble.Stop();
    }

    void OnLog(object sender, string message) => Console.WriteLine("[BLE] {0}", message);
    void OnSessionEstablished(object sender, Guid deviceId) =>
        Console.WriteLine("[BLE] 認証済みの接続: {0}", deviceId);
    void OnButton(object sender, ButtonEventArgs e) =>
        Dispatcher.UIThread.Invoke(() => { if (!stopped) input.HandleButton(e); });
    void OnSlider(object sender, SliderEventArgs e) =>
        Dispatcher.UIThread.Invoke(() => { if (!stopped) input.HandleSlider(e); });
    void OnProfile(object sender, ProfileChangeEventArgs e) =>
        Dispatcher.UIThread.Invoke(() => { if (!stopped) input.ChangeProfile(e.DeviceId, e.Profile); });
    void OnLayoutRequested(object sender, Guid deviceId) =>
        Dispatcher.UIThread.Invoke(() => { if (!stopped) _ = synchronization.SendLayoutAsync(deviceId); });
    void OnWatchdog(object sender, EventArgs e) => input.CheckStuckKeys();
    void OnActiveProfileChanged(DeviceConfig device, int profile) => synchronization.InvalidateVolume(device.Id);
    // COMの音量取得をUIスレッドに限定するためDispatcherTimerを使う。
    void OnVolumePoll(object sender, EventArgs e) => synchronization.PollVolume();

    // スマホで音量を動かしている間は 500ms のポーリングを待たずに現在値を返す。
    // 相対バーの背景の表示が指の動きに遅れないようにするため。
    void OnVolumeAdjusted(Guid deviceId) => synchronization.PollVolume();

    static byte[] BuildInfoPayload()
    {
        // 認証前に全端末へ返す静的情報。端末別のサイズは認証後のレイアウトで送る。
        var payload = new List<byte> { CrkProtocol.ProtocolVersion, DefaultLayout.ProfileCount };
        payload.AddRange(Encoding.UTF8.GetBytes(Environment.MachineName));
        return payload.ToArray();
    }
}
