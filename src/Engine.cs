using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Exceptions;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;
using SDL;
using static SDL.SDL3;

namespace ConfigPad;

/// <param name="Key">Names the same pad again after a restart or replug. <see cref="Id"/> doesn't.</param>
public sealed record PadInfo(uint Id, string Name, bool PlayStation, bool Guessed, string Key);

/// <summary>Reads the real pads and drives a virtual Xbox pad for each one in use. SDL and ViGEm are touched only
/// from the engine's own thread; the UI talks to it through the volatile members below.</summary>
public sealed unsafe class Engine : IDisposable
{
    // The virtual pad identifies as a wireless Xbox 360 pad, a real type that never shows up
    // over USB as a pad itself. That is how we avoid reading our own output back as input.
    const ushort VirtualVid = 0x045E, VirtualPid = 0x028F;

    volatile Profile _profile = new();
    volatile Dictionary<string, Profile> _layouts = [];
    volatile PadState _input = new(), _output = new();
    volatile PadInfo[] _pads = [];
    volatile PadInfo? _current;
    volatile bool _wantOn, _isOn, _quit;
    volatile string? _error;
    volatile uint _wanted;
    volatile Hiding _hiding;
    readonly Hider? _hider;
    readonly Thread _thread;

    /// <summary>For pads that <see cref="SetLayouts"/> doesn't name.</summary>
    public Profile Profile { set => _profile = value.Clone(); }
    /// <summary>Layouts by pad key.</summary>
    public void SetLayouts(IEnumerable<KeyValuePair<string, Profile>> byKey) =>
        _layouts = byKey.ToDictionary(x => x.Key, x => x.Value.Clone());
    public PadState Input => _input;
    public PadState Output => _output;
    public IReadOnlyList<PadInfo> Pads => _pads;
    public PadInfo? Current => _current;
    public bool On { get => _isOn; set { if (value) _error = null; _wantOn = value; } }
    public string? Error => _error;
    public bool DriverMissing => _error != null && _driverMissing;
    volatile bool _driverMissing;
    /// <summary>Whether games are kept from reading the real pads.</summary>
    public Hiding Hiding => _hiding;
    public string? HidingError => _hider?.Error;
    public void Use(uint id) => _wanted = id;

    public Engine(Hider? hider = null)
    {
        _hider = hider;
        _thread = new Thread(Run) { IsBackground = true, Name = "Pad engine", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public void Dispose()
    {
        _quit = true;
        _thread.Join(3000);
    }

    // Every pad stays open so that pressing a button on any of them can select it.
    readonly Dictionary<uint, nint> _open = [];
    bool _currentUsed;
    ViGEmClient? _client;

    /// <summary>One virtual pad and the real pad feeding it.</summary>
    sealed class Slot(IXbox360Controller pad, string key)
    {
        public readonly IXbox360Controller Pad = pad;
        public string Key = key;
        public PadState Sent = new();
        public volatile int Rumble;
        public int LastRumble;
        public long NextRumble;
    }
    const int MaxSlots = 4;
    readonly List<Slot> _slots = [];
    /// <summary>Pads that had a button pressed. Drift doesn't count, and an empty adapter port never gets here.</summary>
    readonly HashSet<string> _used = [];
    readonly HashSet<string> _hide = [];

    void Run()
    {
        try
        {
            _hider?.Release(); // left over if the last run crashed
            SDL_SetHint(SDL_HINT_JOYSTICK_ALLOW_BACKGROUND_EVENTS, "1");
            SDL_SetHint("SDL_JOYSTICK_THREAD", "1");
            SDL_SetHint(SDL_HINT_NO_SIGNAL_HANDLERS, "1");
            if (!SDL_Init(SDL_InitFlags.SDL_INIT_GAMEPAD))
            {
                _error = "Could not start controller input: " + SDL_GetError();
                return;
            }
            Loop();
        }
        catch (Exception e) { _error = "Controller input stopped: " + e.Message; }
        finally
        {
            TurnOff();
            foreach (var g in _open.Values) SDL_CloseGamepad((SDL_Gamepad*)g);
            SDL_Quit();
        }
    }

    void Loop()
    {
        long nextScan = 0, nextHide = 0;
        while (!_quit)
        {
            SDL_PumpEvents();
            SDL_FlushEvents(0, uint.MaxValue);
            SDL_UpdateGamepads();

            long now = Environment.TickCount64;
            if (now >= nextScan || _open.Values.Any(g => !SDL_GamepadConnected((SDL_Gamepad*)g)))
            {
                Scan();
                nextScan = now + 500;
            }

            var states = new Dictionary<string, PadState>();
            foreach (var p in _pads)
            {
                if (!_open.TryGetValue(p.Id, out var g)) continue;
                var s = states[p.Key] = Read((SDL_Gamepad*)g);
                if (Pressed(s)) _used.Add(p.Key);
            }
            FollowFirstPress(states);

            if (_wantOn && !_isOn) { TurnOn(); nextHide = now + 1000; }
            else if (!_wantOn && _isOn) TurnOff();
            else if (_isOn && now >= nextHide) { HidePads(false); nextHide = now + 1000; }

            var current = _current;
            _input = current != null && states.TryGetValue(current.Key, out var input) ? input : new PadState();
            _output = Mapper.Apply(LayoutOf(current?.Key), _input);

            if (_isOn)
            {
                ShareSlots();
                foreach (var slot in _slots)
                {
                    var output = states.TryGetValue(slot.Key, out var real) ? Mapper.Apply(LayoutOf(slot.Key), real) : new PadState();
                    if (!output.Same(slot.Sent)) Submit(slot, output);
                    Vibrate(slot, slot.Rumble, now);
                }
            }
            SDL_Delay(states.Count == 0 ? 50u : 2u);
        }
    }

    Profile LayoutOf(string? key) => key != null && _layouts.TryGetValue(key, out var p) ? p : _profile;

    SDL_Gamepad* Real(string key) =>
        _pads.FirstOrDefault(p => p.Key == key) is { } p && _open.TryGetValue(p.Id, out var g) ? (SDL_Gamepad*)g : null;

    void Vibrate(Slot slot, int rumble, long now)
    {
        if (rumble == slot.LastRumble && (rumble == 0 || now < slot.NextRumble)) return;
        var g = Real(slot.Key);
        if (g != null) SDL_RumbleGamepad(g, (ushort)((rumble >> 8) * 257), (ushort)((rumble & 255) * 257), 3000);
        slot.LastRumble = rumble;
        slot.NextRumble = now + 2000;
    }

    /// <summary>Gives every pad in use its own virtual pad. A virtual pad stays when its real one is
    /// unplugged, so the game keeps its player, and the next new pad to be used takes it over.</summary>
    void ShareSlots()
    {
        if (_slots.Count == 1 && !_used.Contains(_slots[0].Key) && _current is { } c) Hand(_slots[0], c.Key);
        foreach (var p in _pads)
        {
            if (!_used.Contains(p.Key) || _slots.Any(s => s.Key == p.Key)) continue;
            var free = _slots.FirstOrDefault(s => !_used.Contains(s.Key)) ?? _slots.FirstOrDefault(s => _pads.All(x => x.Key != s.Key));
            if (free != null) Hand(free, p.Key);
            else if (_slots.Count < MaxSlots && !AddSlot(p.Key)) return;
        }
    }

    void Hand(Slot slot, string key)
    {
        if (slot.Key == key) return;
        Vibrate(slot, 0, 0);
        slot.Key = key;
    }

    void Scan()
    {
        var found = new List<PadInfo>();
        var hide = new List<string>();
        using (var ids = SDL_GetJoysticks())
        {
            for (int i = 0; ids != null && i < ids.Count; i++)
            {
                var id = ids[i];
                if (SDL_GetJoystickVendorForID(id) == VirtualVid && SDL_GetJoystickProductForID(id) == VirtualPid) continue;
                bool guessed = _guessed.Contains((uint)id);
                if (!SDL_IsGamepad(id))
                {
                    if (!GuessLayout(id)) continue;
                    guessed = true;
                }
                var type = SDL_GetGamepadTypeForID(id);
                var key = DeviceId.FromPath(SDL_GetJoystickPathForID(id));
                if (key == null)
                {
                    var model = (Vid: SDL_GetJoystickVendorForID(id), Pid: SDL_GetJoystickProductForID(id));
                    var same = DeviceId.XboxPads(model.Vid, model.Pid);
                    hide.AddRange(same);
                    key = same.FirstOrDefault(k => found.All(p => p.Key != k)) ?? $"PAD\\VID_{model.Vid:X4}&PID_{model.Pid:X4}\\{found.Count}";
                }
                else hide.Add(key);
                if (found.Any(p => p.Key == key)) key += $"\\{id}";
                found.Add(new PadInfo((uint)id, (SDL_GetGamepadNameForID(id) ?? "Controller").Trim(),
                    type is SDL_GamepadType.SDL_GAMEPAD_TYPE_PS3 or SDL_GamepadType.SDL_GAMEPAD_TYPE_PS4
                        or SDL_GamepadType.SDL_GAMEPAD_TYPE_PS5, guessed, key));
            }
        }
        if (!found.SequenceEqual(_pads))
        {
            _pads = [.. found];
            _seen = [.. hide.SelectMany(DeviceId.ToHide)];
        }

        foreach (var id in _open.Keys.Where(id => found.All(p => p.Id != id)).ToList())
        {
            SDL_CloseGamepad((SDL_Gamepad*)_open[id]);
            _open.Remove(id);
        }
        foreach (var p in found.Where(p => !_open.ContainsKey(p.Id)))
        {
            var g = SDL_OpenGamepad((SDL_JoystickID)p.Id);
            if (g != null) _open[p.Id] = (nint)g;
        }

        if (found.All(p => p.Id != _wanted)) _wanted = 0;
        var ready = found.Where(p => _open.ContainsKey(p.Id)).ToList();
        Select(ready.FirstOrDefault(p => p.Id == _wanted)
            ?? ready.FirstOrDefault(p => p.Id == _current?.Id) ?? ready.FirstOrDefault());
    }

    string[] _seen = [];

    /// <summary>Hides newly seen pads. The driver is only bothered when something changed or didn't work yet.</summary>
    void HidePads(bool first)
    {
        if (_hider == null) return;
        bool more = false;
        foreach (var id in _seen) more |= _hide.Add(id);
        if (first || more || _hiding != Hiding.Hidden) _hiding = _hider.Hide(_hide);
    }

    void Select(PadInfo? pick)
    {
        if (pick?.Id != _current?.Id) _currentUsed = false;
        _current = pick;
    }

    /// <summary>Until the chosen pad is used or picked by hand, follow whichever pad gets a press.
    /// Twin-port adapters report a pad on both ports even when one is empty.</summary>
    void FollowFirstPress(Dictionary<string, PadState> states)
    {
        if (_currentUsed || _wanted != 0) return;
        var pressed = _pads.Where(p => states.TryGetValue(p.Key, out var s) && Pressed(s)).ToList();
        if (pressed.Count == 0) return;
        if (pressed.All(p => p.Id != _current?.Id)) Select(pressed[0]);
        _currentUsed = true;
    }

    static bool Pressed(PadState s) => s.Buttons.Any(v => v > 0.5f);

    readonly HashSet<uint> _guessed = [], _rejected = [];

    /// <summary>Unbranded pads SDL has no layout for get the order most of them share.</summary>
    bool GuessLayout(SDL_JoystickID id)
    {
        if (_rejected.Contains((uint)id)) return false;
        var joy = SDL_OpenJoystick(id);
        if (joy == null) return false;
        int buttons = SDL_GetNumJoystickButtons(joy), axes = SDL_GetNumJoystickAxes(joy);
        int hats = SDL_GetNumJoystickHats(joy);
        SDL_CloseJoystick(joy);
        if (buttons < 8 || axes < 2) { _rejected.Add((uint)id); return false; }

        byte* text = stackalloc byte[33];
        SDL_GUIDToString(SDL_GetJoystickGUIDForID(id), text, 33);
        var guid = System.Runtime.InteropServices.Marshal.PtrToStringUTF8((nint)text);
        var name = (SDL_GetJoystickNameForID(id) ?? "USB pad").Replace(",", " ").Trim();
        var map = $"{guid},{name},platform:Windows,y:b0,b:b1,a:b2,x:b3,leftshoulder:b4,rightshoulder:b5,lefttrigger:b6,righttrigger:b7,leftx:a0,lefty:a1,";
        if (buttons >= 10) map += "back:b8,start:b9,";
        if (buttons >= 12) map += "leftstick:b10,rightstick:b11,";
        if (axes >= 4) map += "rightx:a2,righty:a3,";
        if (hats > 0) map += "dpup:h0.1,dpright:h0.2,dpdown:h0.4,dpleft:h0.8,";
        if (SDL_AddGamepadMapping(map) < 0 || !SDL_IsGamepad(id)) { _rejected.Add((uint)id); return false; }
        _guessed.Add((uint)id);
        return true;
    }

    static readonly (Ctl, SDL_GamepadButton)[] Buttons =
    [
        (Ctl.A, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_SOUTH), (Ctl.B, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_EAST),
        (Ctl.X, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_WEST), (Ctl.Y, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_NORTH),
        (Ctl.LB, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_LEFT_SHOULDER), (Ctl.RB, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_RIGHT_SHOULDER),
        (Ctl.Back, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_BACK), (Ctl.Start, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_START),
        (Ctl.Guide, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_GUIDE),
        (Ctl.L3, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_LEFT_STICK), (Ctl.R3, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_RIGHT_STICK),
        (Ctl.Up, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_UP), (Ctl.Down, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_DOWN),
        (Ctl.Left, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_LEFT), (Ctl.Right, SDL_GamepadButton.SDL_GAMEPAD_BUTTON_DPAD_RIGHT),
    ];

    static PadState Read(SDL_Gamepad* g)
    {
        var s = new PadState();
        foreach (var (c, b) in Buttons) if (SDL_GetGamepadButton(g, b)) s[c] = 1;
        s[Ctl.LT] = Math.Max(0, Axis(g, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFT_TRIGGER));
        s[Ctl.RT] = Math.Max(0, Axis(g, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_RIGHT_TRIGGER));
        s.LX = Axis(g, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFTX);
        s.LY = -Axis(g, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFTY);
        s.RX = Axis(g, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_RIGHTX);
        s.RY = -Axis(g, SDL_GamepadAxis.SDL_GAMEPAD_AXIS_RIGHTY);
        return s;
    }

    static float Axis(SDL_Gamepad* g, SDL_GamepadAxis a) => Math.Clamp(SDL_GetGamepadAxis(g, a) / 32767f, -1, 1);

    void TurnOn()
    {
        try { _client = new ViGEmClient(); }
        catch (Exception e) { Fail(e); return; }
        // Hide first, so a game never sees a real pad and its virtual one together.
        HidePads(true);
        _isOn = AddSlot(_current?.Key ?? "");
        if (!_isOn) TurnOff();
    }

    bool AddSlot(string key)
    {
        try
        {
            var v = _client!.CreateXbox360Controller(VirtualVid, VirtualPid);
            var slot = new Slot(v, key);
            v.AutoSubmitReport = false;
            v.FeedbackReceived += (_, e) => slot.Rumble = e.LargeMotor << 8 | e.SmallMotor;
            v.Connect();
            _slots.Add(slot);
            Submit(slot, slot.Sent);
            return true;
        }
        catch (Exception e) { Fail(e); return false; }
    }

    void Fail(Exception e)
    {
        _wantOn = false;
        _driverMissing = e is VigemBusNotFoundException;
        _error = _driverMissing
            ? "The ViGEmBus driver is missing, so games cannot receive the new mapping."
            : "Could not create the virtual pad: " + e.Message;
    }

    void TurnOff()
    {
        foreach (var slot in _slots)
        {
            Vibrate(slot, 0, 0);
            try { slot.Pad.Disconnect(); } catch { /* already gone */ }
        }
        _slots.Clear();
        _client?.Dispose();
        _client = null;
        _hider?.Release();
        _hide.Clear();
        _hiding = Hiding.Off;
        _isOn = false;
    }

    static readonly (Ctl, Xbox360Button)[] Outputs =
    [
        (Ctl.A, Xbox360Button.A), (Ctl.B, Xbox360Button.B), (Ctl.X, Xbox360Button.X), (Ctl.Y, Xbox360Button.Y),
        (Ctl.LB, Xbox360Button.LeftShoulder), (Ctl.RB, Xbox360Button.RightShoulder),
        (Ctl.Back, Xbox360Button.Back), (Ctl.Start, Xbox360Button.Start), (Ctl.Guide, Xbox360Button.Guide),
        (Ctl.L3, Xbox360Button.LeftThumb), (Ctl.R3, Xbox360Button.RightThumb),
        (Ctl.Up, Xbox360Button.Up), (Ctl.Down, Xbox360Button.Down), (Ctl.Left, Xbox360Button.Left), (Ctl.Right, Xbox360Button.Right),
    ];

    static void Submit(Slot slot, PadState s)
    {
        var v = slot.Pad;
        foreach (var (c, b) in Outputs) v.SetButtonState(b, s[c] > 0);
        v.SetSliderValue(Xbox360Slider.LeftTrigger, (byte)MathF.Round(s[Ctl.LT] * 255));
        v.SetSliderValue(Xbox360Slider.RightTrigger, (byte)MathF.Round(s[Ctl.RT] * 255));
        v.SetAxisValue(Xbox360Axis.LeftThumbX, (short)(s.LX * 32767));
        v.SetAxisValue(Xbox360Axis.LeftThumbY, (short)(s.LY * 32767));
        v.SetAxisValue(Xbox360Axis.RightThumbX, (short)(s.RX * 32767));
        v.SetAxisValue(Xbox360Axis.RightThumbY, (short)(s.RY * 32767));
        v.SubmitReport();
        slot.Sent = s;
    }
}
