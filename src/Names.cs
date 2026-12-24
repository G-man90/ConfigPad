namespace ConfigPad;

/// <summary>Button names for the two looks. Short names go on the drawing and pills.</summary>
public static class Names
{
    static readonly Dictionary<Ctl, (string Xbox, string Ps)> Long = new()
    {
        [Ctl.Off] = ("Off", "Off"),
        [Ctl.A] = ("A", "Cross"), [Ctl.B] = ("B", "Circle"), [Ctl.X] = ("X", "Square"), [Ctl.Y] = ("Y", "Triangle"),
        [Ctl.LB] = ("LB", "L1"), [Ctl.RB] = ("RB", "R1"), [Ctl.LT] = ("LT", "L2"), [Ctl.RT] = ("RT", "R2"),
        [Ctl.Back] = ("Back", "Select"), [Ctl.Start] = ("Start", "Start"), [Ctl.Guide] = ("Guide", "PS"),
        [Ctl.L3] = ("Left stick click", "L3"), [Ctl.R3] = ("Right stick click", "R3"),
        [Ctl.Up] = ("D-pad up", "D-pad up"), [Ctl.Down] = ("D-pad down", "D-pad down"),
        [Ctl.Left] = ("D-pad left", "D-pad left"), [Ctl.Right] = ("D-pad right", "D-pad right"),
        [Ctl.LsUp] = ("Left stick up", "Left stick up"), [Ctl.LsDown] = ("Left stick down", "Left stick down"),
        [Ctl.LsLeft] = ("Left stick left", "Left stick left"), [Ctl.LsRight] = ("Left stick right", "Left stick right"),
        [Ctl.RsUp] = ("Right stick up", "Right stick up"), [Ctl.RsDown] = ("Right stick down", "Right stick down"),
        [Ctl.RsLeft] = ("Right stick left", "Right stick left"), [Ctl.RsRight] = ("Right stick right", "Right stick right"),
    };

    public static string Of(Ctl c, bool ps) => ps ? Long[c].Ps : Long[c].Xbox;

    public static string Short(Ctl c, bool ps) => c switch
    {
        Ctl.A when ps => "✕", Ctl.B when ps => "○", Ctl.X when ps => "□", Ctl.Y when ps => "△",
        Ctl.L3 => "L3", Ctl.R3 => "R3",
        Ctl.Up => "↑", Ctl.Down => "↓", Ctl.Left => "←", Ctl.Right => "→",
        Ctl.LsUp => "L↑", Ctl.LsDown => "L↓", Ctl.LsLeft => "L←", Ctl.LsRight => "L→",
        Ctl.RsUp => "R↑", Ctl.RsDown => "R↓", Ctl.RsLeft => "R←", Ctl.RsRight => "R→",
        _ => Of(c, ps),
    };

    public static string Of(StickTo s, bool ps) => s switch
    {
        StickTo.LeftStick => "Left stick", StickTo.RightStick => "Right stick", StickTo.DPad => "D-pad",
        StickTo.FaceButtons => ps ? "Shape buttons" : "A B X Y", _ => "Off",
    };
}

/// <summary>Something that can be selected for editing: one button, or a whole stick.</summary>
public readonly record struct Part(Ctl Button, bool IsStick = false, bool IsRight = false)
{
    public static readonly Part LeftStick = new(Ctl.Off, true), RightStick = new(Ctl.Off, true, true);

    public static readonly Part[] All =
    [
        new(Ctl.A), new(Ctl.B), new(Ctl.X), new(Ctl.Y), new(Ctl.Up), new(Ctl.Down), new(Ctl.Left), new(Ctl.Right),
        LeftStick, RightStick, new(Ctl.L3), new(Ctl.R3), new(Ctl.LB), new(Ctl.RB), new(Ctl.LT), new(Ctl.RT),
        new(Ctl.Back), new(Ctl.Start), new(Ctl.Guide),
    ];

    public StickMap Map(Profile p) => IsRight ? p.RightStick : p.LeftStick;
    public StickTo NormalStick => IsRight ? StickTo.RightStick : StickTo.LeftStick;

    public string Normal(bool ps) => IsStick ? Names.Of(NormalStick, ps) : Names.Of(Button, ps);
    public string Now(Profile p, bool ps) => IsStick ? Names.Of(Map(p).To, ps) : Names.Of(p[Button], ps);
    public bool IsOff(Profile p) => IsStick ? Map(p).To == StickTo.Off : p[Button] == Ctl.Off;

    public bool IsChanged(Profile p)
    {
        if (!IsStick) return p[Button] != Button;
        var m = Map(p);
        return m.To != NormalStick || m.InvertX || m.InvertY || m.DeadZone > 0;
    }

    public void Reset(Profile p)
    {
        if (!IsStick) { p[Button] = Button; return; }
        if (IsRight) p.RightStick = new() { To = StickTo.RightStick }; else p.LeftStick = new() { To = StickTo.LeftStick };
    }

    public bool IsPressed(PadState s) => !IsStick ? s[Button] >= Mapper.TriggerPress
        : IsRight ? MathF.Abs(s.RX) + MathF.Abs(s.RY) > .25f : MathF.Abs(s.LX) + MathF.Abs(s.LY) > .25f;
}
