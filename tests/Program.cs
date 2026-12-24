// Plain console checks. The end-to-end part plugs in simulated PS4 and Xbox pads as the
// "real" controller, runs the engine, and reads the result back the way a game would (XInput).
using System.Runtime.InteropServices;
using ConfigPad;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets.DualShock4;
using Nefarius.ViGEm.Client.Targets.Xbox360;

if (args.Contains("list"))
{
    using var e = new Engine();
    Thread.Sleep(2000);
    foreach (var x in e.Pads) Console.WriteLine($"{x}{(x == e.Current ? "  (in use)" : "")}");
    var i = e.Input;
    Console.WriteLine($"resting: LX {i.LX:0.000} LY {i.LY:0.000} RX {i.RX:0.000} RY {i.RY:0.000}, pressed: {string.Join(" ", Enumerable.Range(1, 17).Where(n => i[(Ctl)n] > 0).Select(n => (Ctl)n))}");
    Console.WriteLine($"{e.Pads.Count} found, error: {e.Error ?? "none"}");
    return 0;
}

int failed = 0;
void Check(string what, bool ok) { Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); if (!ok) failed++; }
PadState S(Action<PadState> f) { var s = new PadState(); f(s); return s; }
bool Near(float a, float b) => MathF.Abs(a - b) < 0.02f;

var p = new Profile();
var full = S(s => { s[Ctl.A] = 1; s[Ctl.LT] = .4f; s.LX = -.3f; s.RY = .7f; });
Check("untouched profile passes everything through", Mapper.Apply(p, full).Same(full));

p[Ctl.A] = Ctl.Y; p[Ctl.Y] = Ctl.A; p[Ctl.B] = Ctl.Off; p[Ctl.X] = Ctl.RT; p[Ctl.RT] = Ctl.LB; p[Ctl.Up] = Ctl.LsUp; p[Ctl.Right] = Ctl.LsRight;
var o = Mapper.Apply(p, S(s => s[Ctl.A] = 1)); Check("A sends Y only", o[Ctl.Y] == 1 && o[Ctl.A] == 0);
o = Mapper.Apply(p, S(s => s[Ctl.B] = 1)); Check("disabled B sends nothing", o.Same(new PadState()));
o = Mapper.Apply(p, S(s => s[Ctl.X] = 1)); Check("button to trigger is a full pull", o[Ctl.RT] == 1 && o[Ctl.X] == 0);
o = Mapper.Apply(p, S(s => s[Ctl.RT] = .1f)); Check("slight trigger pull does not press LB", o[Ctl.LB] == 0);
o = Mapper.Apply(p, S(s => s[Ctl.RT] = .5f)); Check("trigger pull presses LB", o[Ctl.LB] == 1 && o[Ctl.RT] == 0);
o = Mapper.Apply(p, S(s => { s[Ctl.Up] = 1; s[Ctl.Right] = 1; })); Check("D-pad moves left stick", o.LY == 1 && o.LX == 1 && o[Ctl.Up] == 0);
p[Ctl.A] = Ctl.A; Check("mapping back to itself clears the change", !p.Buttons.ContainsKey(Ctl.A));

p = new Profile(); p.LeftStick.To = StickTo.DPad;
o = Mapper.Apply(p, S(s => s.LY = .9f)); Check("stick up is D-pad up only", o[Ctl.Up] == 1 && o[Ctl.Left] + o[Ctl.Right] + o[Ctl.Down] == 0 && o.LY == 0);
o = Mapper.Apply(p, S(s => { s.LY = -.6f; s.LX = -.6f; })); Check("stick diagonal is two directions", o[Ctl.Down] == 1 && o[Ctl.Left] == 1);
o = Mapper.Apply(p, S(s => s.LY = .3f)); Check("small stick push does nothing", o.Same(new PadState()));
p = new Profile(); p.RightStick.To = StickTo.Off; p.LeftStick.DeadZone = .2; p.LeftStick.InvertY = true;
o = Mapper.Apply(p, S(s => { s.RX = 1; s.LY = 1; })); Check("disabled stick, inverted stick", o.RX == 0 && Near(o.LY, -1));
o = Mapper.Apply(p, S(s => s.LX = .19f)); Check("dead zone ignores drift", o.LX == 0);
o = Mapper.Apply(p, S(s => s.LX = .6f)); Check("dead zone rescales", Near(o.LX, .5f));

var shaky = S(s => { s.LX = .9f; s.LY = -.4f; s.RX = .1f; s[Ctl.B] = 1; s[Ctl.A] = 1; });
p = new Profile(); Check("normal pad is drawn as it moves", Mapper.Shown(p, shaky).Same(shaky));
p.LeftStick.To = StickTo.Off; p.RightStick.DeadZone = .2; p[Ctl.B] = Ctl.Off; o = Mapper.Shown(p, shaky);
Check("disabled stick is drawn still, disabled button still shows", o.LX == 0 && o.LY == 0 && o[Ctl.B] == 1 && o[Ctl.A] == 1);
Check("drift inside the dead zone is drawn still", o.RX == 0);

var file = Path.Combine(Path.GetTempPath(), $"configpad-{Guid.NewGuid():N}.json");
var st = Store.Load(file); st.Current[Ctl.A] = Ctl.Y; st.Current.LeftStick.To = StickTo.DPad; st.Save(file);
var back = Store.Load(file); Check("mappings survive save and load", back.Current[Ctl.A] == Ctl.Y && back.Current.LeftStick.To == StickTo.DPad);
File.WriteAllText(file, "{nope"); Check("damaged file starts fresh and keeps a copy", Store.Load(file).Profiles.Count == 1 && File.Exists(file + ".broken"));
File.Delete(file); File.Delete(file + ".broken");

Console.WriteLine("-- layouts per controller");
PadInfo Pad(uint id, string name, string key) => new(id, name, false, false, key);
var one = Pad(1, "Twin", @"HID\VID_0810&PID_0001&COL01\6&A&0&0000");
var two = Pad(2, "Twin", @"HID\VID_0810&PID_0001&COL02\6&A&0&0001");
var other = Pad(3, "Sony", @"HID\VID_054C&PID_05C4\7&B&0&0000");
st = new Store { Profiles = [new Profile { Name = "a" }, new Profile { Name = "b" }], Selected = 1 };
Check("the layout in use before stays in use", st.Meet([one]) && st.Pads[one.Key] == 1 && st.Profiles.Count == 2);
Check("a known pad changes nothing", !st.Meet([one]));
Check("a second pad gets its own layout", st.Meet([one, two]) && st.Pads[two.Key] == 2 && st.Profiles[2].Name == "Twin" && st.Pads[one.Key] == 1);
Check("another model gets its own too", st.Meet([one, two, other]) && st.Pads[other.Key] == 3);
var port = other with { Key = @"HID\VID_054C&PID_05C4\7&C&0&0000" };
Check("moving a pad to another port keeps its layout", st.Meet([one, two, port]) && st.Pads[port.Key] == 3 && !st.Pads.ContainsKey(other.Key) && st.Profiles.Count == 4);
st.Selected = 1; st.DeleteSelected();
Check("deleting a layout keeps the other pads on theirs", st.Selected == 0 && st.Pads[one.Key] == 0 && st.Pads[two.Key] == 1 && st.Pads[port.Key] == 2);
st.Save(file); back = Store.Load(file); File.Delete(file);
Check("pads and their layouts survive save and load", back.Pads.Count == 3 && back.Pads[port.Key] == 2);

Console.WriteLine("-- hiding the real pad");
Check("device path becomes the Windows id", DeviceId.FromPath(@"\\?\hid#vid_0810&pid_0001&col01#6&2dd04f5b&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}") == @"HID\VID_0810&PID_0001&COL01\6&2DD04F5B&0&0000" && DeviceId.FromPath("XInput#0") == null);
Check("lists survive the driver's format", HidHideDriver.Parse(HidHideDriver.Format(["x", "yy"])).SequenceEqual(["x", "yy"]) && HidHideDriver.Parse(HidHideDriver.Format([])).Count == 0);
var record = file + ".hidden";
var fake = new FakeHide { Devices = ["theirs"] };
var hider = new Hider(fake, record, "me");
Check("pad is hidden, ConfigPad still allowed", hider.Hide(["P1"]) == Hiding.Hidden && fake.Active && fake.Apps.SequenceEqual(["me"]) && fake.Devices.SequenceEqual(["theirs", "P1"]));
hider.Hide(["P1", "p2"]); hider.Release();
Check("release restores what was there", !fake.Active && fake.Devices.SequenceEqual(["theirs"]) && !File.Exists(record));
new Hider(fake, record, "me").Hide(["P1"]); new Hider(fake, record, "me").Release();
Check("a crash is cleaned up next time", !fake.Active && fake.Devices.SequenceEqual(["theirs"]) && !File.Exists(record));
fake.Active = true; hider.Hide(["P1", "THEIRS"]); hider.Release();
Check("a user's own HidHide setup is kept", fake.Active && fake.Devices.SequenceEqual(["theirs"]));
fake.Installed = false; Check("missing driver is reported", hider.Hide(["P1"]) == Hiding.NoDriver && !File.Exists(record));

bool WaitFor(Func<bool> f, int ms = 8000) { for (int t = 0; t < ms; t += 20) { if (f()) return true; Thread.Sleep(20); } return f(); }
XI.Pad? Game(int slot) => XI.XInputGetState(slot, out var x) == 0 ? x.Pad : null;
HashSet<int> Slots() => [.. Enumerable.Range(0, 4).Where(i => Game(i) != null)];

using var client = new ViGEmClient();
foreach (var kind in new[] { "PS4", "Xbox" })
{
    Console.WriteLine($"-- simulated {kind} pad");
    using var engine = new Engine();
    Thread.Sleep(1200);
    var already = engine.Pads.Select(x => x.Id).ToHashSet();
    var ds = kind == "PS4" ? client.CreateDualShock4Controller() : null;
    var xb = kind == "Xbox" ? client.CreateXbox360Controller() : null;
    if (ds != null) ds.Connect(); else xb!.Connect();
    void Press(bool d) { if (ds != null) ds.SetButtonState(DualShock4Button.Cross, d); else xb!.SetButtonState(Xbox360Button.A, d); }
    void PushUp(bool d) { if (ds != null) ds.SetAxisValue(DualShock4Axis.LeftThumbY, d ? (byte)0 : (byte)128); else xb!.SetAxisValue(Xbox360Axis.LeftThumbY, d ? short.MaxValue : (short)0); }

    bool seen = WaitFor(() => engine.Pads.Any(x => !already.Contains(x.Id)));
    Check("pad is detected", seen);
    if (!seen) continue;
    var info = engine.Pads.First(x => !already.Contains(x.Id));
    Console.WriteLine("     " + info);
    engine.Use(info.Id);
    Check("pad opens", WaitFor(() => engine.Current?.Id == info.Id));
    Check("brand recognised", info.PlayStation == (kind == "PS4"));

    var map = new Profile(); map[Ctl.A] = Ctl.Y; map.LeftStick.To = StickTo.DPad;
    engine.Profile = map;
    var before = Slots();
    engine.On = true;
    Check("virtual pad appears to games", WaitFor(() => Slots().Except(before).Any()));
    Console.WriteLine("     error: " + (engine.Error ?? "none"));
    int slot = Slots().Except(before).FirstOrDefault(-1);
    Thread.Sleep(1500);
    Check("engine ignores its own virtual pad", engine.Pads.Count == already.Count + 1);

    Press(true); Check("A reaches the game as Y", WaitFor(() => Game(slot)?.Buttons == 0x8000, 2000));
    var sw = System.Diagnostics.Stopwatch.StartNew();
    Press(false); while (Game(slot)?.Buttons != 0 && sw.ElapsedMilliseconds < 2000) { }
    Check($"release arrives ({sw.Elapsed.TotalMilliseconds:0.0} ms)", sw.ElapsedMilliseconds < 100);
    PushUp(true); Check("stick reaches the game as D-pad up", WaitFor(() => Game(slot) is { Buttons: 1, LY: 0 }, 2000)); PushUp(false);

    int motors = 0;
    if (ds != null) ds.FeedbackReceived += (_, e) => motors = e.LargeMotor; else xb!.FeedbackReceived += (_, e) => motors = e.LargeMotor;
    var vib = new XI.Vib { L = 40000 }; XI.XInputSetState(slot, ref vib);
    Check("vibration is passed back to the pad", WaitFor(() => motors > 100, 2000));

    if (ds != null) ds.Disconnect(); else xb!.Disconnect();
    Check("unplugging is noticed", WaitFor(() => engine.Pads.Count == already.Count));
    engine.On = false;
    Check("turning off removes the virtual pad", WaitFor(() => Game(slot) == null));
}

Console.WriteLine("-- two pads at once, different layouts");
{
    var hide = new FakeHide();
    using var engine = new Engine(new Hider(hide, record, "me"));
    Thread.Sleep(1200);
    var already = engine.Pads.Select(x => x.Id).ToHashSet();
    var ds = client.CreateDualShock4Controller(); var xb = client.CreateXbox360Controller();
    ds.Connect(); xb.Connect();
    Check("both are detected", WaitFor(() => engine.Pads.Count == already.Count + 2));
    var fresh = engine.Pads.Where(x => !already.Contains(x.Id)).ToList();
    var ps = fresh.First(x => x.PlayStation); var xp = fresh.First(x => !x.PlayStation);
    var toY = new Profile(); toY[Ctl.A] = Ctl.Y; var toB = new Profile(); toB[Ctl.A] = Ctl.B;
    engine.SetLayouts([new(ps.Key, toY), new(xp.Key, toB)]);
    engine.Use(ps.Id);
    var before = Slots();
    engine.On = true;
    Check("one virtual pad to start with", WaitFor(() => Slots().Except(before).Count() == 1));
    ds.SetButtonState(DualShock4Button.Cross, true);
    xb.SetButtonState(Xbox360Button.A, true);
    bool Sent(ushort b) => Slots().Except(before).Any(i => Game(i)?.Buttons == b);
    Check("each reaches the game through its own pad and layout", WaitFor(() => Sent(0x8000) && Sent(0x2000)));
    Check("exactly two virtual pads", Slots().Except(before).Count() == 2);
    Check("real pads are hidden", engine.Hiding == Hiding.Hidden && hide.Devices.Count >= 2);
    Console.WriteLine("     " + string.Join("\n     ", hide.Devices));
    ds.SetButtonState(DualShock4Button.Cross, false);
    Check("letting go of one leaves the other held", WaitFor(() => !Sent(0x8000) && Sent(0x2000)));
    engine.On = false;
    Check("turning off removes both and shows the real pads", WaitFor(() => !Slots().Except(before).Any() && hide.Devices.Count == 0 && !hide.Active));
    ds.Disconnect(); xb.Disconnect();
}
Console.WriteLine(failed == 0 ? "All passed" : $"{failed} failed");
return failed;

static class XI
{
    [StructLayout(LayoutKind.Sequential)] public struct Pad { public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; }
    [StructLayout(LayoutKind.Sequential)] public struct State { public uint Packet; public Pad Pad; }
    [StructLayout(LayoutKind.Sequential)] public struct Vib { public ushort L, R; }
    [DllImport("xinput1_4.dll")] public static extern int XInputGetState(int i, out State s);
    [DllImport("xinput1_4.dll")] public static extern int XInputSetState(int i, ref Vib v);
}

sealed class FakeHide : IHideDriver, IHideSession
{
    public bool Installed = true;
    public List<string> Apps { get; set; } = [];
    public List<string> Devices { get; set; } = [];
    public bool Active { get; set; }
    public bool AppsAreBlocked => false;
    public bool Try(Action<IHideSession> work) { if (Installed) work(this); return Installed; }
}
