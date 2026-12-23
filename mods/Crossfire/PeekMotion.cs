namespace EZGGCrossfire;

public enum Style { Swing, Wide, Jiggle, Jump, Crouch }

/// <summary>Move to a point on the peek line (0 is the hiding spot), then wait there.</summary>
public readonly record struct Leg(float To, float Speed, float Wait, bool Jump = false, bool Crouch = false);

/// <summary>
/// Moves a bot along its peek line the way a player does: speeds up, runs, counter-strafes to a stop.
/// Pure maths; the game code pushes the bot towards Position with Velocity.
/// </summary>
public sealed class PeekMotion(IReadOnlyList<Leg> legs, float start = 0)
{
    private const float Accelerate = 1350, Brake = 2300;
    private int _leg;
    private float _wait;
    private bool _arrived, _jumped;

    public float Position { get; private set; } = start;
    public float Velocity { get; private set; }
    public bool Crouch { get; private set; }
    public bool Done => _leg >= legs.Count;

    /// <summary>True on the one tick the bot should leave the ground.</summary>
    public bool Step(float dt)
    {
        if (Done) { Velocity = 0; return false; }
        var leg = legs[_leg];
        if (_arrived)
        {
            Velocity = 0;
            _wait -= dt;
            if (_wait <= 0) { _leg++; _arrived = _jumped = false; if (!Done) Crouch = false; }
            return false;
        }

        var left = leg.To - Position;
        var toward = MathF.Sign(left);
        var speed = Velocity * toward;
        var stopping = speed > 0 && speed * speed / (2 * Brake) >= MathF.Abs(left);
        speed = stopping ? MathF.Max(speed - Brake * dt, 30) : MathF.Min(speed + (speed < 0 ? Brake : Accelerate) * dt, leg.Speed);
        var move = speed * dt;
        if (toward == 0 || move >= MathF.Abs(left))
        {
            Position = leg.To;
            Velocity = 0;
            _arrived = true;
            _wait = leg.Wait;
            Crouch = leg.Crouch;
            return false;
        }
        Position += toward * move;
        Velocity = toward * speed;
        if (!leg.Jump || _jumped || speed < leg.Speed * 0.6f) return false;
        return _jumped = true;
    }

    private static float Between(Random r, float a, float b) => a + (float)r.NextDouble() * (b - a);

    /// <param name="edge">Where cover ends</param>
    /// <param name="open">Where head and chest are in full view</param>
    /// <param name="wide">As far out as the ground allows</param>
    public static List<Leg> Plan(Style style, float edge, float open, float wide, float speed, Random r)
    {
        var stay = Between(r, 1.6f, 2.6f);
        var legs = new List<Leg>();
        switch (style)
        {
            case Style.Wide:
                legs.Add(new(wide, speed, stay));
                break;
            case Style.Jump:
                legs.Add(new(wide, speed, stay, Jump: true));
                break;
            case Style.Crouch:
                legs.Add(new(open, speed, stay, Crouch: true));
                break;
            case Style.Jiggle:
                for (var n = r.Next(1, 4); n > 0; n--)
                {
                    legs.Add(new(edge + (open - edge) * Between(r, 0.45f, 0.8f), speed, 0));
                    legs.Add(new(edge * 0.5f, speed, Between(r, 0.05f, 0.35f)));
                }
                legs.Add(new(open, speed, stay));
                break;
            default:
                legs.Add(new(open + (wide - open) * Between(r, 0, 0.5f), speed, stay));
                break;
        }
        // Nobody died: fall back behind cover and get ready to swing again.
        legs.Add(new(0, speed, Between(r, 0.4f, 1.1f)));
        return legs;
    }
}
