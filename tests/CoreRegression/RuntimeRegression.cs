using CustomRemoteKey.Behaviours;
using CustomRemoteKey.Ble;
using CustomRemoteKey.Model;
using CustomRemoteKey.Runtime;

static class RuntimeRegression
{
    internal static void Run(Action<string, Action> test, Action<bool, string> check)
    {
        test("input routing: sender selects behaviour, not editor", () =>
        {
            var a = DeviceConfig.CreateDefault("a");
            var b = DeviceConfig.CreateDefault("b");
            var first = new RecordingBehaviour();
            var second = new RecordingBehaviour();
            a.Profiles[0].GetOrCreate(0).Behaviour = first;
            b.Profiles[0].GetOrCreate(0).Behaviour = second;
            var input = new RemoteInputController(id => id == a.Id ? a : id == b.Id ? b : null);
            input.HandleButton(new ButtonEventArgs(b.Id, 0, 0, true));
            input.HandleButton(new ButtonEventArgs(Guid.NewGuid(), 0, 0, true));
            input.HandleButton(new ButtonEventArgs(a.Id, 99, 0, true));
            check(first.Presses == 0 && second.Presses == 1, "wrong device handled input");
            input.ReleaseAll();
            check(second.Releases == 1, "input was not released");
        });

        test("profile change: release before view notification, optional view update", () =>
        {
            var d = DeviceConfig.CreateDefault("device");
            var action = new RecordingBehaviour();
            d.Profiles[0].GetOrCreate(0).Behaviour = action;
            var input = new RemoteInputController(id => id == d.Id ? d : null);
            int updates = 0;
            input.ProfileChanged += (device, profile) =>
            {
                check(action.Releases == 1 && device.ActiveProfile == profile, "notification before release");
                updates++;
            };
            input.HandleButton(new ButtonEventArgs(d.Id, 0, 0, true));
            check(input.ChangeProfile(d.Id, 1), "profile rejected");
            check(input.ChangeProfile(d.Id, 2, notifyView: false) && updates == 1, "editor rebuilt unnecessarily");
            check(!input.ChangeProfile(d.Id, 99) && d.ActiveProfile == 2, "invalid profile applied");
        });

        test("slider routing: mode mismatch ignored, absolute change observed", () =>
        {
            var d = DeviceConfig.CreateDefault("device");
            var action = new RecordingSlider();
            d.Profiles[0].SliderCount = 1;
            d.Profiles[0].Sliders[0].Behaviour = action;
            var input = new RemoteInputController(id => id == d.Id ? d : null);
            int observed = 0;
            input.AbsoluteSliderChanged += (id, value) => { check(id == d.Id && value == 42, "wrong observation"); observed++; };
            input.HandleSlider(SliderEventArgs.Delta(d.Id, 0, 0, 1));
            input.HandleSlider(SliderEventArgs.Absolute(d.Id, 0, 0, 42));
            check(action.Absolute == 42 && action.Deltas == 0 && observed == 1, "slider routing");
        });

        test("layout sync: selected profile, visible labels, end before volume", () =>
        {
            var d = VolumeDevice();
            var p = d.Profiles[0];
            p.Cols = 1; p.Rows = 1;
            p.GetOrCreate(0).Label = "visible";
            p.Buttons.Add(new ButtonConfig { Col = 5, Row = 5, Label = "hidden" });
            var transport = new RecordingTransport(d.Id);
            var sync = new PhoneStateSynchronizer(transport, id => id == d.Id ? d : null, () => 0.5f);
            check(sync.SendLayoutAsync(d.Id, 0).IsCompletedSuccessfully, "layout send failed");
            check(transport.Frames.All(f => f.Target == d.Id), "wrong recipient");
            check(transport.Frames.Select(f => f.Data[0]).SequenceEqual(new byte[] { 0x10, 0x11, 0x16, 0x12, 0x15 }), "layout frame order");
            check(transport.Frames.Last().Data[3] == 128, "initial volume");
            check(sync.BuildLayoutFrames(Guid.NewGuid()).Count == 0, "unknown target received layout");
        });

        test("label sync: empty label clears remote value and MTU bounds bytes", () =>
        {
            var d = DeviceConfig.CreateDefault("device");
            var transport = new RecordingTransport(d.Id) { Pdu = 33 };
            var sync = new PhoneStateSynchronizer(transport, _ => d, () => null);
            d.Profiles[0].GetOrCreate(0).Label = "日本語";
            check(sync.SendLabelAsync(d.Id, 0, 0).IsCompletedSuccessfully, "label send failed");
            check(transport.Frames[0].Data.Length == 6, "MTU byte budget");
            check(System.Text.Encoding.UTF8.GetString(transport.Frames[0].Data[3..]) == "日", "split UTF-8 character");
            d.Profiles[0].GetOrCreate(0).Label = "";
            check(sync.SendLabelAsync(d.Id, 0, 0).IsCompletedSuccessfully, "empty label send failed");
            check(transport.Frames[1].Data.SequenceEqual(new byte[] { 0x11, 0, 0 }), "empty label not sent");
        });

        test("volume sync: ignore jitter and own input, resend on reconnect", () =>
        {
            var d = VolumeDevice();
            var transport = new RecordingTransport(d.Id);
            float level = 0.5f;
            var sync = new PhoneStateSynchronizer(transport, _ => d, () => level);
            sync.PollVolume(); sync.PollVolume();
            check(transport.Frames.Count == 1, "unchanged volume repeated");
            level = 129f / 255f; sync.PollVolume();
            check(transport.Frames.Count == 1, "one-step jitter repeated");
            level = 180f / 255f; sync.ObserveAbsoluteSlider(d.Id, 180); sync.PollVolume();
            check(transport.Frames.Count == 1, "own movement echoed");
            transport.Connected.Clear(); sync.PollVolume();
            transport.Connected.Add(d.Id); sync.PollVolume();
            check(transport.Frames.Count == 2 && transport.Frames.Last().Data[3] == 180, "reconnect volume missing");
            check(sync.SendProfileAsync(d.Id, 0).IsCompletedSuccessfully, "profile send failed");
            sync.PollVolume();
            check(transport.Frames.Count == 4 && transport.Frames.Last().Data[0] == 0x15,
                "same volume not resent after profile rebuild");
        });

        test("volume sync: per-device active profile and relative slider exclusion", () =>
        {
            var a = VolumeDevice(); var b = VolumeDevice();
            a.Profiles[1] = a.Profiles[0];
            a.ActiveProfile = 1;
            b.Profiles[0].Sliders[0].Mode = SliderMode.Relative;
            var transport = new RecordingTransport(a.Id); transport.Connected.Add(b.Id);
            var sync = new PhoneStateSynchronizer(transport, id => id == a.Id ? a : b, () => 0.25f);
            sync.PollVolume();
            check(transport.Frames.Count == 1 && transport.Frames[0].Target == a.Id
                && transport.Frames[0].Data[1] == 1, "relative or wrong recipient/profile");
        });
    }

    static DeviceConfig VolumeDevice()
    {
        var d = DeviceConfig.CreateDefault("volume");
        d.Profiles[0].SliderCount = 1;
        d.Profiles[0].Sliders[0].Behaviour = new VolumeSliderBehaviour();
        return d;
    }

    sealed class RecordingTransport : IPhoneStateTransport
    {
        public readonly List<(Guid Target, byte[] Data)> Frames = new();
        public readonly List<Guid> Connected = new();
        public int Pdu = 247;
        public RecordingTransport(Guid device) => Connected.Add(device);
        public int PduSizeFor(Guid deviceId) => Pdu;
        public List<Guid> AuthenticatedDeviceIds() => Connected.ToList();
        public Task NotifyStateAsync(byte[] payload, Guid target)
        {
            Frames.Add((target, payload.ToArray()));
            return Task.CompletedTask;
        }
    }

    sealed class RecordingSlider : SliderBehaviour
    {
        public override string Kind => "recording";
        public int Absolute = -1, Deltas;
        public override void OnAbsolute(byte value) => Absolute = value;
        public override void OnDelta(sbyte delta) => Deltas++;
    }
}
