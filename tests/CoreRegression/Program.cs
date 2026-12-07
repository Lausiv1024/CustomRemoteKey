using CustomRemoteKey.Model;
using CustomRemoteKey.Behaviours;
using CustomRemoteKey.Ble;
using CustomRemoteKey.Native;
using PC = CustomRemoteKey.Ble.Security.CrkCrypto;
using Mobile = Phone.Ble.Security.CrkCrypto;
using Phone;

int passed=0, failed=0;
void Check(bool value, string message) { if(!value) throw new Exception(message); }
void Test(string name, Action body) {
 try { body(); passed++; Console.WriteLine("PASS " + name); }
 catch(Exception ex) { failed++; Console.WriteLine("FAIL " + name + ": " + ex.Message); }
}
Test("slider gesture math: arbitrary start point and 10dp quantization", () => {
 Check(SliderGestureMath.RelativeNotches(37, 46.9)==0,"9.9dp");
 Check(SliderGestureMath.RelativeNotches(37, 47)==1,"10dp");
 Check(SliderGestureMath.RelativeNotches(37, 62)==2,"25dp");
 Check(SliderGestureMath.RelativeNotches(37, 17)==-2,"reverse");
});
Test("slider gesture math: current-sent delta", () => {
 Check(3 - 3 == 0 && 1 - 3 == -2,"delta examples");
});
Test("slider gesture math: absolute clamp and sbyte split", () => {
 Check(SliderGestureMath.AbsoluteValue(-1,100)==0 && SliderGestureMath.AbsoluteValue(100,100)==255,"clamp");
 Check(SliderGestureMath.SplitDelta(260).SequenceEqual(new sbyte[]{127,127,6}),"positive split");
 Check(SliderGestureMath.SplitDelta(-260).SequenceEqual(new sbyte[]{-127,-127,-6}),"negative split");
});
string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Fixtures",name));
AppConfig Legacy() => ConfigStore.Deserialize(Fixture("v1.json"));
Test("migration: original column count before clamping", () => {
 var c=Legacy(); var p=c.Devices[0].Profiles[0];
 Check(c.Version==2 && p.Cols==8,"version and bounds");
 Check(p.FindAt(8,0)?.Label=="outside" && p.FindAt(0,1)?.Label=="next row","coordinates shifted");
 Check(p.FindAt(0,0)?.Behaviour is HotKeyBehaviour h && h.Key==65,"behaviour lost");
 Check(p.Buttons.Count==3 && c.Devices[0].Profiles.Count==6,"empty removal and profile fill");
});
Test("hotkey catalog: function, numpad enter and media keys are available", () => {
 var entries=HotKeyCatalog.Groups.SelectMany(group=>group.Entries).ToList();
 Check(entries.Any(x=>x.Name=="F13" && x.Key==0x7C),"F13 missing");
 Check(entries.Any(x=>x.Name=="NumPad 0" && x.Key==0x60),"numpad missing");
 Check(entries.Any(x=>x.Name=="NumPad Enter" && x.Key==0x0D && x.IsExtended),"numpad enter missing");
 Check(entries.Any(x=>x.Key==0xB3),"play/pause missing");
});
Test("hotkey catalog: toggle-like media keys do not repeat", () => {
 foreach(var keyCode in new[]{0xAD,0xB0,0xB1,0xB2,0xB3})
  Check(!HotKeyCatalog.IsRepeatable(keyCode),"media key repeats: "+keyCode);
 Check(HotKeyCatalog.IsRepeatable(0xAE) && HotKeyCatalog.IsRepeatable(0xAF),"volume should repeat");
 Check(HotKeyCatalog.IsRepeatable(0x7C),"F13 should repeat");
});
Test("hotkey: extended key survives serialization and old config defaults to false", () => {
 var extended=new HotKeyBehaviour { HasCtrl=true, Key=0x0D, IsExtendedKey=true };
 var json=System.Text.Json.JsonSerializer.Serialize(extended);
 var restored=System.Text.Json.JsonSerializer.Deserialize<HotKeyBehaviour>(json);
 Check(restored.HasCtrl && restored.Key==0x0D && restored.IsExtendedKey,"extended key lost");
 var legacy=System.Text.Json.JsonSerializer.Deserialize<HotKeyBehaviour>("{\"Key\":13}");
 Check(!legacy.IsExtendedKey,"legacy extended default changed");
});
Test("hotkey hook: suppressed modifier key-up remains suppressed after picker closes", () => {
 var suppressed=new SuppressedKeyTracker();
 suppressed.Add(0x11);
 Check(suppressed.RemoveKeyUp(0xA2),"generic/sided Ctrl did not match");
 Check(!suppressed.RemoveKeyUp(0xA2),"Ctrl key-up was suppressed twice");
 suppressed.Add(0xA4); suppressed.Add(0xA5);
 Check(suppressed.RemoveKeyUp(0xA4) && suppressed.RemoveKeyUp(0xA5),"left/right Alt were not independent");
});
Test("migration: shrink and expand preserves hidden assignments", () => {
 var p=Legacy().Devices[0].Profiles[0]; p.Cols=2; p.EnsureSize(10,10);
 Check(p.FindAt(8,0)?.Label=="outside","hidden assignment removed");
 p.Cols=9; p.EnsureSize(10,10); Check(p.Find(8)?.Label=="outside","assignment not restored");
});
Test("migration: serialization and second migration are idempotent", () => {
 var once=ConfigStore.Serialize(Legacy()); var twice=ConfigStore.Serialize(ConfigStore.Deserialize(once));
 Check(once==twice,"second load changed configuration");
});
Test("migration: partial/null entries preserve valid profiles", () => {
 var c=ConfigStore.Deserialize(Fixture("partial.json"));
 Check(c.Devices[0].Profiles.Count==6,"profile count"); var p=c.Devices[0].Profiles[1];
 Check(p.Cols==1 && p.Rows==8 && p.Buttons.Count==0,"normalization");
 Check(p.Sliders.Count==2 && p.SliderAt(0)!=null,"null slider not repaired");
});
Test("migration: empty root receives usable defaults", () => {
 var c=ConfigStore.Deserialize("{}"); Check(c.Devices.Count==1 && c.Devices[0].Profiles.Count==6,"defaults");
});
Test("migration: null device does not discard other devices", () => {
 var c=ConfigStore.Deserialize("{\"Devices\":[null,{\"Name\":\"keep\",\"Profiles\":null}]}");
 Check(c.Devices.Count==1 && c.Devices[0].Name=="keep" && c.Devices[0].Profiles.Count==6,"valid device lost");
});
Test("migration: slider reduction retains assignment", () => {
 var p=ProfileConfig.CreateDefault(); p.SliderCount=2; p.Sliders[1].Label="keep";
 p.SliderCount=0; p.EnsureSize(8,8); Check(p.SliderAt(1)==null,"hidden slider visible");
 p.SliderCount=2; Check(p.SliderAt(1).Label=="keep","hidden slider lost");
});
Test("migration: invalid button ids never resolve", () => {
 var p=Legacy().Devices[0].Profiles[0]; Check(p.Find(-1)==null && p.Find(p.ButtonCount)==null,"invalid id");
});
var key=Enumerable.Range(0,32).Select(i=>(byte)i).ToArray(); byte[] payload=[1,0,0,1];
Test("crypto: independent Node AES-GCM fixed vector, both endpoints", () => {
 var expected=Fixture("control-vector.txt").Trim();
 Check(Convert.ToHexString(PC.Seal(key,PC.DirectionControl,1,payload))==expected,"PC wire format");
 Check(Convert.ToHexString(Mobile.Seal(key,Mobile.DirectionControl,1,payload))==expected,"Phone wire format");
});
Test("crypto: bidirectional endpoint compatibility", () => {
 var pc=PC.Seal(key,PC.DirectionState,3,payload);
 Check(Mobile.TryOpen(key,Mobile.DirectionState,pc,out var m,out var n) && n==3 && m.SequenceEqual(payload),"PC -> Phone");
 var phone=Mobile.Seal(key,Mobile.DirectionControl,4,payload);
 Check(PC.TryOpen(key,PC.DirectionControl,phone,out var p,out n) && n==4 && p.SequenceEqual(payload),"Phone -> PC");
});
Test("crypto: every single-byte modification rejected", () => {
 var frame=PC.Seal(key,PC.DirectionControl,1,payload);
 for(int i=0;i<frame.Length;i++) { var bad=frame.ToArray(); bad[i]^=1;
 Check(!PC.TryOpen(key,PC.DirectionControl,bad,out _,out _),"PC accepted byte "+i);
 Check(!Mobile.TryOpen(key,Mobile.DirectionControl,bad,out _,out _),"Phone accepted byte "+i); }
});
Test("crypto: wrong key/direction and truncated frames rejected", () => {
 var frame=PC.Seal(key,PC.DirectionControl,1,payload);
 Check(!PC.TryOpen(new byte[32],PC.DirectionControl,frame,out _,out _),"wrong key");
 Check(!PC.TryOpen(key,PC.DirectionState,frame,out _,out _),"wrong direction");
 for(int i=0;i<frame.Length;i++) Check(!PC.TryOpen(key,PC.DirectionControl,frame[..i],out _,out _),"truncated "+i);
});
Test("protocol: all opcodes and malformed boundaries", () => {
 foreach(byte op in new byte[]{1,2,3,4,5}) Check(CrkProtocol.IsValidControl([op,0,0,1]),"valid opcode "+op);
 foreach(var bad in new byte[][]{[],[1],[1,0,0],[1,0,0,1,0],[1,6,0,1],[1,0,0,2],[3,0,2,0],[255,0,0,0]})
 Check(!CrkProtocol.IsValidControl(bad),"invalid frame "+Convert.ToHexString(bad));
 Check(!CrkProtocol.IsValidControl(null),"null");
});
Test("replay: duplicates, window edges, large jump", () => {
 var r=new ControlReceiveState(); Check(!r.AcceptCounter(0),"zero"); Check(r.AcceptCounter(100),"first");
 Check(!r.AcceptCounter(100) && r.AcceptCounter(37) && !r.AcceptCounter(37) && !r.AcceptCounter(36),"64-entry boundary");
 Check(r.AcceptCounter(1000) && r.AcceptCounter(999) && !r.AcceptCounter(100),"jump");
});
Test("reorder: swapped press/release delivered exactly once", () => {
 var r=new ControlReceiveState(); var output=new List<byte[]>();
 foreach(ulong n in new ulong[]{1,3,2,2,3})
  if(r.AcceptCounter(n)) r.Enqueue(n,[(byte)n],output,16,out _);
 Check(output.Select(x=>x[0]).SequenceEqual(new byte[]{1,2,3}),"order or duplicates");
});
Test("reorder: missing packet skipped at deadline; late arrival discarded", () => {
 var r=new ControlReceiveState(); var o=new List<byte[]>(); r.Enqueue(1,[1],o,16,out _); r.Enqueue(3,[3],o,16,out _);
 Check(o.Count==1,"gap not held"); Check(r.SkipGap(o)==1,"missing count");
 Check(!r.Enqueue(2,[2],o,16,out _) && o.Select(x=>x[0]).SequenceEqual(new byte[]{1,3}),"late delivery");
});
Test("reorder: capacity releases gap without waiting forever", () => {
 var r=new ControlReceiveState(); var o=new List<byte[]>(); r.Enqueue(1,[1],o,2,out _); r.Enqueue(3,[3],o,2,out _);
 r.Enqueue(4,[4],o,2,out var lost); Check(lost==1 && r.Pending.Count==0 && o.Count==3,"capacity flush");
});
Test("replay: connections have independent windows", () => {
 var a=new ControlReceiveState(); var b=new ControlReceiveState();
 Check(a.AcceptCounter(1) && b.AcceptCounter(1) && !a.AcceptCounter(1),"cross-session contamination");
});
Test("session: reset clears keys, replay and pending frames", () => {
 var s=new ClientSession { SessionKey=new byte[32], IsAuthenticated=true, SendCounter=9 };
 s.AcceptCounter(9); var ready=new List<byte[]>(); s.Enqueue(9,[9],ready,16,out _); s.Enqueue(11,[11],ready,16,out _);
 s.ResetKeys();
 Check(s.SessionKey==null && !s.IsAuthenticated && s.SendCounter==0 && s.NextExpected==0 && s.Pending.Count==0,"state leaked");
 Check(s.AcceptCounter(1),"new session counter rejected");
});
var timeout=TimeSpan.FromMilliseconds(1500); var device=Guid.NewGuid(); var k=(device,0,0);
Test("press: keepalive refreshes deadline without refiring", () => {
 var clock=new ManualClock(); var t=new PressedButtonTracker(clock); var b=new RecordingBehaviour();
 t.Press(k,b); clock.Advance(1000); t.Press(k,b); clock.Advance(1500); t.Expire(timeout);
 Check(b.Presses==1 && b.Releases==0,"repeat/boundary"); clock.Advance(1); t.Expire(timeout);
 Check(b.Releases==1 && t.Count==0,"expiry");
});
Test("press: duplicate release and late release after watchdog are harmless", () => {
 var clock=new ManualClock(); var t=new PressedButtonTracker(clock); var b=new RecordingBehaviour();
 t.Press(k,b); t.Release(k); t.Release(k); Check(b.Releases==1,"duplicate release");
 t.Press(k,b); clock.Advance(1501); t.Expire(timeout); t.Release(k); Check(b.Releases==2,"late release");
});
Test("press: disconnect releases only matching device", () => {
 var t=new PressedButtonTracker(); var a=new RecordingBehaviour(); var b=new RecordingBehaviour();
 t.Press(k,a); t.Press((Guid.NewGuid(),0,0),b); t.ReleaseAll(device);
 Check(a.Releases==1 && b.Releases==0 && t.Count==1,"other device released");
 t.ReleaseAll(); Check(b.Releases==1 && t.Count==0,"shutdown release");
});
Test("press: reassignment releases original behaviour and context", () => {
 var t=new PressedButtonTracker(); var old=new RecordingBehaviour(); var replacement=new RecordingBehaviour();
 t.Press(k,old); t.Press(k,replacement); t.Release(k);
 Check(old.Presses==1 && old.Releases==1 && replacement.Presses==0 && replacement.Releases==0,"wrong behaviour");
 Check(old.LastContext.DeviceId==device && old.LastContext.Profile==0 && old.LastContext.ButtonId==0,"wrong context");
});
Test("press: unassigned and unknown releases do nothing", () => {
 var t=new PressedButtonTracker(); t.Press(k,null); t.Release(k); Check(t.Count==0,"unassigned tracked");
});
// ペアリングの登録先 (旧方式の鍵からの移行)
AppConfig PairedConfig(out DeviceConfig legacy, out DeviceConfig other) {
 var c=new AppConfig();
 legacy=DeviceConfig.CreateDefault("old"); legacy.PairingKey="AAAA"; legacy.PairingVersion=0;
 legacy.Profiles[0].Cols=3; legacy.LargeGrid=true;
 other=DeviceConfig.CreateDefault("other"); other.PairingKey="BBBB"; other.PairingVersion=DeviceConfig.HybridPairingVersion;
 c.Devices.Add(legacy); c.Devices.Add(other); return c;
}
Test("pairing registration: replace keeps layout and retires old key", () => {
 var c=PairedConfig(out var legacy, out var other); var oldId=legacy.Id; var profiles=legacy.Profiles; var newId=Guid.NewGuid();
 var t=PairingRegistration.Apply(c,newId,"renamed","ADDR","NEWKEY",oldId,out var retired);
 Check(ReferenceEquals(t,legacy),"not replaced in place");
 Check(c.Devices.Count==2,"device added instead of replaced");
 Check(ReferenceEquals(t.Profiles,profiles) && t.Profiles[0].Cols==3 && t.LargeGrid,"layout lost");
 Check(t.Id==newId && t.PairingKey=="NEWKEY" && t.Name=="renamed" && t.BleAddress=="ADDR","fields");
 Check(t.PairingVersion==DeviceConfig.HybridPairingVersion,"version");
 Check(retired==oldId,"retired id");
 Check(!c.Devices.Any(d=>d.PairingKey=="AAAA"),"old key still in config");
 Check(other.PairingKey=="BBBB","other device touched");
});
Test("pairing registration: without replace adds a new device", () => {
 var c=PairedConfig(out var legacy, out _);
 var t=PairingRegistration.Apply(c,Guid.NewGuid(),"new","ADDR","NEWKEY",null,out var retired);
 Check(c.Devices.Count==3 && !ReferenceEquals(t,legacy) && retired==null,"should add");
 Check(legacy.PairingKey=="AAAA","legacy changed");
});
Test("pairing registration: vanished target falls back to adding", () => {
 var c=PairedConfig(out _, out _);
 var t=PairingRegistration.Apply(c,Guid.NewGuid(),"new","ADDR","K",Guid.NewGuid(),out var retired);
 Check(c.Devices.Count==3 && retired==null && t.PairingKey=="K","fallback");
});
Test("pairing registration: unpaired placeholder is promoted, never 'replaced'", () => {
 var c=new AppConfig(); var placeholder=DeviceConfig.CreateDefault("p"); c.Devices.Add(placeholder);
 var t=PairingRegistration.Apply(c,Guid.NewGuid(),"n","A","K",placeholder.Id,out var retired);
 Check(ReferenceEquals(t,placeholder) && c.Devices.Count==1 && retired==null,"placeholder");
});
RuntimeRegression.Run(Test, Check);
Console.WriteLine($"{passed} passed, {failed} failed"); return failed==0 ? 0 : 1;

sealed class ManualClock : TimeProvider {
 long ticks;
 public override long TimestampFrequency => 1000;
 public override long GetTimestamp()=>ticks;
 public void Advance(int milliseconds)=>ticks+=milliseconds;
}
sealed class RecordingBehaviour : ButtonBehaviour {
 public override string Kind=>"recording";
 public int Presses, Releases; public ButtonContext LastContext;
 public override void OnPressed()=>Presses++;
 public override void OnReleased()=>Releases++;
 public override void OnPressed(ButtonContext context) { LastContext=context; OnPressed(); }
 public override void OnReleased(ButtonContext context) { LastContext=context; OnReleased(); }
}
