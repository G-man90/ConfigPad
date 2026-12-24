namespace ConfigPad;

/// <summary>Everything a pad control can be, or be turned into. A..Right are physical controls;
/// the stick directions exist only as targets.</summary>
public enum Ctl
{
    Off,
    A, B, X, Y, LB, RB, LT, RT, Back, Start, Guide, L3, R3, Up, Down, Left, Right,
    LsUp, LsDown, LsLeft, LsRight, RsUp, RsDown, RsLeft, RsRight,
}

public enum StickTo { LeftStick, RightStick, DPad, FaceButtons, Off }

public sealed class StickMap
{
    public StickTo To { get; set; }
    public double DeadZone { get; set; }
    /// <summary>How far to push before a stick acting as buttons counts as pressed.</summary>
    public double PressAt { get; set; } = 0.5;
    public bool InvertX { get; set; }
    public bool InvertY { get; set; }
}

public sealed class Profile
{
    public string Name { get; set; } = "My mapping";
    /// <summary>Only controls that differ from normal are stored.</summary>
    public Dictionary<Ctl, Ctl> Buttons { get; set; } = [];
    public StickMap LeftStick { get; set; } = new() { To = StickTo.LeftStick };
    public StickMap RightStick { get; set; } = new() { To = StickTo.RightStick };

    public Ctl this[Ctl input]
    {
        get => Buttons.GetValueOrDefault(input, input);
        set { if (value == input) Buttons.Remove(input); else Buttons[input] = value; }
    }

    public Profile Clone(string? name = null) => new()
    {
        Name = name ?? Name,
        Buttons = new(Buttons),
        LeftStick = Copy(LeftStick),
        RightStick = Copy(RightStick),
    };

    static StickMap Copy(StickMap s) => new()
    { To = s.To, DeadZone = s.DeadZone, PressAt = s.PressAt, InvertX = s.InvertX, InvertY = s.InvertY };
}

/// <summary>Button values run 0..1, sticks -1..1 with up and right positive.</summary>
public sealed class PadState
{
    public readonly float[] Buttons = new float[(int)Ctl.Right + 1];
    public float LX, LY, RX, RY;

    public float this[Ctl c]
    {
        get => Buttons[(int)c];
        set => Buttons[(int)c] = value;
    }

    public bool Same(PadState o) => LX == o.LX && LY == o.LY && RX == o.RX && RY == o.RY
        && Buttons.AsSpan().SequenceEqual(o.Buttons);
}

public static class Mapper
{
    // Low enough to feel instant, high enough to ignore a worn trigger that never rests at zero.
    public const float TriggerPress = 0.15f;
    // sin(22.5 degrees): splits the circle into eight equal directions.
    const float EightWay = 0.3827f;

    public static PadState Apply(Profile p, PadState src)
    {
        var o = new PadState();
        for (var c = Ctl.A; c <= Ctl.Right; c++)
        {
            float v = src[c];
            if (v <= 0) continue;
            Send(o, p[c], v);
        }
        Stick(p.LeftStick, src.LX, src.LY, o);
        Stick(p.RightStick, src.RX, src.RY, o);
        (o.LX, o.LY) = (Math.Clamp(o.LX, -1, 1), Math.Clamp(o.LY, -1, 1));
        (o.RX, o.RY) = (Math.Clamp(o.RX, -1, 1), Math.Clamp(o.RY, -1, 1));
        return o;
    }

    /// <summary>The pad as the window should draw it: a disabled stick, or one inside its
    /// dead zone, rests in the middle. Buttons always show.</summary>
    public static PadState Shown(Profile p, PadState src)
    {
        var o = new PadState();
        for (var c = Ctl.A; c <= Ctl.Right; c++) o[c] = src[c];
        if (Moves(p.LeftStick, src.LX, src.LY)) (o.LX, o.LY) = (src.LX, src.LY);
        if (Moves(p.RightStick, src.RX, src.RY)) (o.RX, o.RY) = (src.RX, src.RY);
        return o;
    }

    static bool Moves(StickMap m, float x, float y) => m.To != StickTo.Off && MathF.Sqrt(x * x + y * y) >= m.DeadZone;

    static void Send(PadState o, Ctl to, float v)
    {
        switch (to)
        {
            case Ctl.Off: break;
            case Ctl.LsUp: o.LY += v; break;
            case Ctl.LsDown: o.LY -= v; break;
            case Ctl.LsLeft: o.LX -= v; break;
            case Ctl.LsRight: o.LX += v; break;
            case Ctl.RsUp: o.RY += v; break;
            case Ctl.RsDown: o.RY -= v; break;
            case Ctl.RsLeft: o.RX -= v; break;
            case Ctl.RsRight: o.RX += v; break;
            case Ctl.LT or Ctl.RT: o[to] = Math.Max(o[to], v); break;
            default: if (v >= TriggerPress) o[to] = 1; break;
        }
    }

    static void Stick(StickMap m, float x, float y, PadState o)
    {
        if (m.InvertX) x = -x;
        if (m.InvertY) y = -y;
        float mag = MathF.Sqrt(x * x + y * y);
        if (mag <= 0 || mag < m.DeadZone) return;

        if (m.To is StickTo.LeftStick or StickTo.RightStick)
        {
            // Rescale so movement starts from zero at the edge of the dead zone.
            if (m.DeadZone > 0)
            {
                float dz = (float)m.DeadZone;
                float k = Math.Max(1, mag) == mag ? 1 : (mag - dz) / (1 - dz) / mag;
                x *= k; y *= k;
            }
            if (m.To == StickTo.LeftStick) { o.LX += x; o.LY += y; } else { o.RX += x; o.RY += y; }
            return;
        }
        if (m.To == StickTo.Off || mag < m.PressAt) return;

        var (up, down, left, right) = m.To == StickTo.DPad
            ? (Ctl.Up, Ctl.Down, Ctl.Left, Ctl.Right) : (Ctl.Y, Ctl.A, Ctl.X, Ctl.B);
        if (y / mag > EightWay) o[up] = 1;
        if (y / mag < -EightWay) o[down] = 1;
        if (x / mag < -EightWay) o[left] = 1;
        if (x / mag > EightWay) o[right] = 1;
    }
}
