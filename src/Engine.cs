using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Exceptions;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;
using SDL;
using static SDL.SDL3;

namespace ConfigPad;

public sealed record PadInfo(uint Id, string Name, bool PlayStation, bool Guessed);

/// <summary>Reads the real pad and drives the virtual Xbox pad. SDL and ViGEm are touched only
/// from the engine's own thread; the UI talks to it through the volatile members below.</summary>
public sealed unsafe class Engine : IDisposable
{
    // The virtual pad identifies as a wireless Xbox 360 pad, a real type that never shows up
    // over USB as a pad itself. That is how we avoid reading our own output back as input.
    const ushort VirtualVid = 0x045E, VirtualPid = 0x028F;

    volatile Profile _profile = new();
    volatile PadState _input = new(), _output = new();
    volatile PadInfo[] _pads = [];
    volatile PadInfo? _current;
    volatile bool _wantOn, _isOn, _quit;
    volatile string? _error;
    volatile uint _wanted;
    volatile int _rumble;
    readonly Thread _thread;

    public Profile Profile { set => _profile = value.Clone(); }
    public PadState Input => _input;
    public PadState Output => _output;
    public IReadOnlyList<PadInfo> Pads => _pads;
    public PadInfo? Current => _current;
    public bool On { get => _isOn; set { if (value) _error = null; _wantOn = value; } }
    public string? Error => _error;
    public bool DriverMissing => _error != null && _driverMissing;
    volatile bool _driverMissing;
    public void Use(uint id) => _wanted = id;

    public Engine()
    {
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
    SDL_Gamepad* _pad;
    bool _currentUsed;
    ViGEmClient? _client;
    IXbox360Controller? _virtual;

    void Run()
    {
        try
        {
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
        long nextScan = 0, nextRumble = 0;
        int lastRumble = 0;
        while (!_quit)
        {
            SDL_PumpEvents();
            SDL_FlushEvents(0, uint.MaxValue);
            SDL_UpdateGamepads();

            long now = Environment.TickCount64;
            if (now >= nextScan || (_pad != null && !SDL_GamepadConnected(_pad)))
            {
                Scan();
                nextScan = now + 500;
            }

            if (_wantOn && _virtual == null) TurnOn();
            else if (!_wantOn && _virtual != null) TurnOff();

            var input = _pad == null ? new PadState() : Read(_pad);
            FollowFirstPress(input);
            var output = Mapper.Apply(_profile, input);
            _input = input;
            if (_virtual != null && !output.Same(_output)) Submit(output);
            _output = output;

            int rumble = _rumble;
            if (_pad != null && (rumble != lastRumble || (rumble != 0 && now >= nextRumble)))
            {
                SDL_RumbleGamepad(_pad, (ushort)((rumble >> 8) * 257), (ushort)((rumble & 255) * 257), 3000);
                lastRumble = rumble;
                nextRumble = now + 2000;
            }
            SDL_Delay(_pad == null ? 50u : 2u);
        }
    }

    void Scan()
    {
        var found = new List<PadInfo>();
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
                found.Add(new PadInfo((uint)id, (SDL_GetGamepadNameForID(id) ?? "Controller").Trim(),
                    type is SDL_GamepadType.SDL_GAMEPAD_TYPE_PS3 or SDL_GamepadType.SDL_GAMEPAD_TYPE_PS4
                        or SDL_GamepadType.SDL_GAMEPAD_TYPE_PS5, guessed));
            }
        }
        if (!found.SequenceEqual(_pads)) _pads = [.. found];

        foreach (var id in _open.Keys.Where(id => found.All(p => p.Id != id)).ToList())
        {
            if ((nint)_pad == _open[id]) _pad = null;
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

    void Select(PadInfo? pick)
    {
        if (pick?.Id != _current?.Id) _currentUsed = false;
        _pad = pick == null ? null : (SDL_Gamepad*)_open[pick.Id];
        _current = pick;
    }

    /// <summary>Until the chosen pad is used or picked by hand, follow whichever pad gets a press.
    /// Twin-port adapters report a pad on both ports even when one is empty.</summary>
    void FollowFirstPress(PadState input)
    {
        if (_currentUsed || _wanted != 0) return;
        if (Pressed(input)) { _currentUsed = true; return; }
        foreach (var p in _pads)
        {
            if (p.Id == _current?.Id || !_open.TryGetValue(p.Id, out var g) || !Pressed(Read((SDL_Gamepad*)g))) continue;
            Select(p);
            return;
        }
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
        try
        {
            _client = new ViGEmClient();
            var v = _client.CreateXbox360Controller(VirtualVid, VirtualPid);
            v.AutoSubmitReport = false;
            v.FeedbackReceived += (_, e) => _rumble = e.LargeMotor << 8 | e.SmallMotor;
            v.Connect();
            _virtual = v;
            _isOn = true;
            Submit(_output);
        }
        catch (Exception e)
        {
            _wantOn = false;
            _client?.Dispose();
            _client = null;
            _driverMissing = e is VigemBusNotFoundException;
            _error = _driverMissing
                ? "The ViGEmBus driver is missing, so games cannot receive the new mapping."
                : "Could not create the virtual pad: " + e.Message;
        }
    }

    void TurnOff()
    {
        try { _virtual?.Disconnect(); } catch { /* already gone */ }
        _client?.Dispose();
        _virtual = null;
        _client = null;
        _rumble = 0;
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

    void Submit(PadState s)
    {
        var v = _virtual!;
        foreach (var (c, b) in Outputs) v.SetButtonState(b, s[c] > 0);
        v.SetSliderValue(Xbox360Slider.LeftTrigger, (byte)MathF.Round(s[Ctl.LT] * 255));
        v.SetSliderValue(Xbox360Slider.RightTrigger, (byte)MathF.Round(s[Ctl.RT] * 255));
        v.SetAxisValue(Xbox360Axis.LeftThumbX, (short)(s.LX * 32767));
        v.SetAxisValue(Xbox360Axis.LeftThumbY, (short)(s.LY * 32767));
        v.SetAxisValue(Xbox360Axis.RightThumbX, (short)(s.RX * 32767));
        v.SetAxisValue(Xbox360Axis.RightThumbY, (short)(s.RY * 32767));
        v.SubmitReport();
    }
}
