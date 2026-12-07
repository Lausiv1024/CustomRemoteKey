using System;
using System.Collections.Generic;
using System.Linq;
using CustomRemoteKey.Behaviours;

namespace CustomRemoteKey.Model;

/// <summary>UIスレッドで使用。テストでは時刻と動作を差し替え、OSにキーを送らない。</summary>
internal sealed class PressedButtonTracker
{
    readonly TimeProvider clock;
    readonly Dictionary<(Guid Device, int Profile, int ButtonId), (long At, ButtonBehaviour Behaviour)> pressed = new();
    internal PressedButtonTracker(TimeProvider clock = null) => this.clock = clock ?? TimeProvider.System;
    internal int Count => pressed.Count;

    internal void Press((Guid Device, int Profile, int ButtonId) key, ButtonBehaviour behaviour)
    {
        if (pressed.TryGetValue(key, out var previous))
        {
            pressed[key] = (clock.GetTimestamp(), previous.Behaviour);
            return;
        }
        if (behaviour == null) return;
        pressed[key] = (clock.GetTimestamp(), behaviour);
        behaviour.OnPressed(Context(key));
    }

    internal void Release((Guid Device, int Profile, int ButtonId) key)
    {
        if (pressed.Remove(key, out var entry)) entry.Behaviour.OnReleased(Context(key));
    }

    internal void Expire(TimeSpan timeout, Action<ButtonContext> onExpired = null)
    {
        long now = clock.GetTimestamp();
        foreach (var entry in pressed.ToArray())
            if (clock.GetElapsedTime(entry.Value.At, now) > timeout)
            {
                onExpired?.Invoke(Context(entry.Key));
                Release(entry.Key);
            }
    }

    internal void ReleaseAll(Guid? device = null)
    {
        foreach (var key in pressed.Keys.ToArray())
            if (!device.HasValue || key.Device == device.Value) Release(key);
    }

    static ButtonContext Context((Guid Device, int Profile, int ButtonId) key) =>
        new(key.Device, key.Profile, key.ButtonId);
}
