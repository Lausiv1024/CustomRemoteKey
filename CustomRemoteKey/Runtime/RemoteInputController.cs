using System;
using CustomRemoteKey.Ble;
using CustomRemoteKey.Model;

namespace CustomRemoteKey.Runtime;

/// <summary>受信した操作を送信元の設定へ振り分ける。呼び出しはUIスレッドで直列化する。</summary>
internal sealed class RemoteInputController
{
    readonly Func<Guid, DeviceConfig> findDevice;
    readonly PressedButtonTracker pressedButtons;
    static readonly TimeSpan StuckKeyTimeout = TimeSpan.FromMilliseconds(1500);
    internal event Action<Guid, byte> AbsoluteSliderChanged;
    internal event Action<DeviceConfig, int> ProfileChanged;

    internal RemoteInputController(Func<Guid, DeviceConfig> findDevice, TimeProvider clock = null)
    {
        this.findDevice = findDevice;
        pressedButtons = new PressedButtonTracker(clock);
    }

    internal void ReleaseAll(Guid? deviceId = null) => pressedButtons.ReleaseAll(deviceId);

    internal void CheckStuckKeys() => pressedButtons.Expire(StuckKeyTimeout, context => Console.WriteLine(
        "Watchdog: {0} {1}/{2} の release が届かないため強制解除",
        findDevice(context.DeviceId)?.Name ?? "?", context.Profile, context.ButtonId));
    internal void HandleButton(ButtonEventArgs e)
    {
        var device = findDevice(e.DeviceId);
        if (device == null)
        {
            Console.WriteLine("Button: 未登録のデバイスからの入力 {0}", e.DeviceId);
            return;
        }

        int profile = e.Profile;
        int buttonId = e.ButtonId;
        bool pressed = e.Pressed;
        if (profile < 0 || profile >= device.Profiles.Count) return;

        var target = device.Profiles[profile].Find(buttonId);
        var key = (e.DeviceId, profile, buttonId);

        if (pressed) pressedButtons.Press(key, target?.Behaviour);
        else pressedButtons.Release(key);
    }

    internal void HandleSlider(SliderEventArgs e)
    {
        // Phase 6d: UI で選んでいるデバイスではなく、**送ってきたデバイス**で解決する。
        var device = findDevice(e.DeviceId);
        if (device == null)
        {
            Console.WriteLine("Slider: 未登録のデバイスからの操作 {0}", e.DeviceId);
            return;
        }
        if (e.Profile < 0 || e.Profile >= device.Profiles.Count) return;

        var def = device.Profiles[e.Profile].SliderAt(e.SliderId);
        if (def == null)
        {
            Console.WriteLine("Slider {0}/{1}: 未定義 ({2})", e.Profile, e.SliderId, device.Name);
            return;
        }

        // 送られてきた種類と定義が食い違っていたら捨てる。スマホ側が古い定義の
        // まま動かしている状態なので、そのまま動作させると別の意味になる。
        bool wantDelta = def.Mode == SliderMode.Relative;
        if (wantDelta != e.IsDelta)
        {
            Console.WriteLine("Slider {0}/{1}: 種類が食い違っています (定義={2} 受信={3})",
                e.Profile, e.SliderId, wantDelta ? "相対" : "絶対", e.IsDelta ? "相対" : "絶対");
            return;
        }

        if (def.Behaviour == null)
        {
            // 動作が未設定。ログだけ出す (6c までの挙動)。
            if (e.IsDelta)
                Console.WriteLine("Slider {0} {1}/{2} 相対: {3:+#;-#;0} (動作なし)",
                    device.Name, e.Profile, e.SliderId, e.DeltaValue);
            else
                Console.WriteLine("Slider {0} {1}/{2} 絶対: {3} (動作なし)",
                    device.Name, e.Profile, e.SliderId, e.Value);
            return;
        }

        if (e.IsDelta) def.Behaviour.OnDelta(e.DeltaValue);
        else def.Behaviour.OnAbsolute(e.Value);

        // 絶対値スライダーを自分で動かしたぶんは、ポーリングが拾って
        // 送り返さないようにする。**送り返すとスマホのツマミが
        // 指の動きと競り合う。**
        if (!e.IsDelta) AbsoluteSliderChanged?.Invoke(e.DeviceId, e.Value);
    }

    internal bool ChangeProfile(Guid deviceId, int profile, bool notifyView = true)
    {
        var device = findDevice(deviceId);
        if (device == null || profile < 0 || profile >= device.Profiles.Count) return false;
        // 面の変更より先に、その端末が保持する入力だけを解除する。
        ReleaseAll(deviceId);
        device.ActiveProfile = profile;
        if (notifyView) ProfileChanged?.Invoke(device, profile);
        return true;
    }
}
