using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media.Imaging;
using static DesktopCat.CatState;

namespace DesktopCat;

public enum CatState { Idle, Sit, Sleep, Walk, Run, Stretch, Play, Chase, Pet, Climb, Crouch, Leap, Land }
public enum Surface { Floor, Left, Right, Ceiling }

public sealed class CatSettings
{
    public bool Paused;
    public bool ChaseEnabled = true;
    public bool PettingEnabled = true;
    public bool ClimbEnabled = true;
    public bool TaskbarMode = true;
    public double Scale = 0.7;
    public double Speed = 1.0;
}

public sealed class CatBrain
{
    enum Mode { Loop, PingPong, Once }

    readonly Random _r = new();
    readonly CatSettings _s;

    public CatState State { get; private set; }
    public Surface Surf { get; private set; } = Surface.Floor;
    public double P { get; private set; } = 300;          // centre position along the current surface
    public bool FacingRight { get; private set; } = true; // direction in the sprite image
    public double WinLeft { get; private set; }
    public double WinTop { get; private set; }
    public double Angle { get; private set; }
    public double Lean { get; private set; }
    public BitmapImage CurrentFrame { get; private set; } = null!;

    double _stateTime, _stateDur, _animTime, _cooldown;
    Rect _b = new(0, 0, 1920, 1080), _cat;
    Point _cursor;
    Rect? _obs;
    bool _wantClimb;

    // leap / flight
    Surface _fromS, _toS;
    double _fromP, _toP, _arc, _flyDur, _flyT;
    Vector _arcDir;
    Point _fromPos, _toPos;
    double _fromAng, _toAng;
    bool _corner, _fall;
    CatState _resume = Walk;
    double _resumeDur = 4;

    // petting
    double _lastC, _petWindow, _petActive;
    int _lastDir, _dirChanges;

    public CatBrain(CatSettings s)
    {
        _s = s;
        Enter(Idle);
        ComputePose();
        UpdateFrame();
    }

    // ---------- geometry helpers ----------
    double Rnd(double a, double b) => a + _r.NextDouble() * (b - a);
    double K => _s.Scale / 0.7;
    double S => FrameLibrary.NativeW * _s.Scale;
    double Pad => 2 * _s.Scale;
    bool IsAirborne => State is Crouch or Leap or Land;

    (double min, double max) PRange(Surface sf)
    {
        double h = S / 2;
        return (sf == Surface.Floor || sf == Surface.Ceiling)
            ? (_b.Left + h, _b.Right - h)
            : (_b.Top + h, _b.Bottom - h);
    }

    Point WinPos(Surface sf, double p)
    {
        double h = S / 2;
        return sf switch
        {
            Surface.Floor => new Point(p - h, _b.Bottom + Pad - S),
            Surface.Ceiling => new Point(p - h, _b.Top - Pad),
            Surface.Left => new Point(_b.Left - Pad, p - h),
            _ => new Point(_b.Right + Pad - S, p - h)
        };
    }

    static double AngleFor(Surface sf) => sf switch
    {
        Surface.Floor => 0, Surface.Left => 90, Surface.Right => -90, _ => 180
    };

    static Vector Normal(Surface sf) => sf switch
    {
        Surface.Floor => new Vector(0, -1),
        Surface.Ceiling => new Vector(0, 1),
        Surface.Left => new Vector(1, 0),
        _ => new Vector(-1, 0)
    };

    static double LerpAngle(double a, double b, double t)
    {
        double d = (((b - a + 540) % 360) + 360) % 360 - 180;
        return a + d * t;
    }

    bool PosAxisIsFacing => Surf == Surface.Floor || Surf == Surface.Left;
    int Dir() => (PosAxisIsFacing == FacingRight) ? 1 : -1;
    void SetDir(int d) => FacingRight = PosAxisIsFacing ? d > 0 : d < 0;
    void Flip(double chance) { if (_r.NextDouble() < chance) FacingRight = !FacingRight; }

    // ---------- states ----------
    void Enter(CatState st, double? dur = null)
    {
        State = st;
        _stateTime = 0;
        _animTime = 0;
        _wantClimb = false;
        double sp = Math.Max(0.2, _s.Speed);
        _stateDur = dur ?? st switch
        {
            Idle => Rnd(2, 5),
            Sit => Rnd(4, 9),
            Sleep => Rnd(12, 30),
            Walk => Rnd(3, 8),
            Run => Rnd(2, 4),
            Stretch => 5 / (3.5 * sp) + 0.8,
            Play => Rnd(3, 5),
            Chase => 8,
            Climb => Rnd(5, 10),
            Crouch => 2 / (6 * sp) + 0.1,
            Land => 2 / (7 * sp) + 0.15,
            _ => 1e9
        };
    }

    void StateEnded()
    {
        if (State == Crouch) StartFlight();
        else Next();
    }

    void RandomDir()
    {
        var (min, max) = PRange(Surf);
        if (P < min + 120 * K) SetDir(1);
        else if (P > max - 120 * K) SetDir(-1);
        else SetDir(_r.Next(2) == 0 ? 1 : -1);
    }

    void Next()
    {
        if (State == Sleep) { Enter(Sit, 2); return; }

        var o = new List<(Action act, double w)>();
        void A(CatState st, double w, Action a) { if (st != State || st == Climb) o.Add((a, w)); }

        switch (Surf)
        {
            case Surface.Floor:
                A(Idle, 2, () => { Flip(0.3); Enter(Idle); });
                A(Sit, 2, () => { Flip(0.3); Enter(Sit); });
                A(Walk, 3, () => { RandomDir(); Enter(Walk); });
                A(Run, 1.2, () => { RandomDir(); Enter(Run); });
                A(Stretch, 1, () => Enter(Stretch));
                A(Play, 1.5, () => Enter(Play));
                A(Crouch, 1.0, HopSame);
                if (State == Sit) A(Sleep, 3, () => Enter(Sleep));
                if (_s.ChaseEnabled && !_cat.Contains(_cursor) && Math.Abs(_cursor.X - P) > 200)
                    A(Chase, 2, () => Enter(Chase));
                if (_s.ClimbEnabled) A(Climb, 1.4, GoClimb);
                break;

            case Surface.Ceiling:
                A(Idle, 1.5, () => Enter(Idle));
                A(Sit, 2, () => Enter(Sit));
                A(Walk, 3, () => { RandomDir(); Enter(Walk); });
                A(Stretch, 0.8, () => Enter(Stretch));
                if (State == Sit) A(Sleep, 3, () => Enter(Sleep));
                A(Crouch, 1.2, () =>
                {
                    var (min, max) = PRange(Surface.Floor);
                    double tp = Math.Clamp(P + Rnd(-250, 250), min, max);
                    BeginLeap(Surface.Floor, tp, 0, new Vector(0, 0), Rnd(0.8, 1.1), true, false, true);
                });
                break;

            default: // walls
                A(Climb, 3, () => { SetDir(_r.NextDouble() < 0.7 ? -1 : 1); Enter(Climb); });
                A(Crouch, 1.2, () =>
                {
                    var other = Surf == Surface.Left ? Surface.Right : Surface.Left;
                    var (min, max) = PRange(other);
                    double tp = Math.Clamp(P + Rnd(-150, 150), min, max);
                    BeginLeap(other, tp, Math.Clamp(_b.Width * 0.12, 80, 200), new Vector(0, -1),
                        Rnd(1.0, 1.4), true, false);
                });
                A(Crouch, 1.0, () =>
                {
                    var (min, max) = PRange(Surface.Floor);
                    double tp = Surf == Surface.Left ? min + Rnd(80, 300) * K : max - Rnd(80, 300) * K;
                    tp = Math.Clamp(tp, min, max);
                    BeginLeap(Surface.Floor, tp, 60 * K, Normal(Surf), Rnd(0.8, 1.1), true, false);
                });
                break;
        }

        if (o.Count == 0) { Enter(Idle); return; }
        double roll = _r.NextDouble() * o.Sum(t => t.w);
        foreach (var t in o)
        {
            roll -= t.w;
            if (roll <= 0) { t.act(); return; }
        }
        o[0].act();
    }

    void GoClimb()
    {
        var (min, max) = PRange(Surf);
        bool nearLeft = (P - min) < (max - P);
        bool left = nearLeft ? _r.NextDouble() < 0.75 : _r.NextDouble() < 0.25;
        SetDir(left ? -1 : 1);
        Enter(Walk, 40);
        _wantClimb = true;
    }

    void HopSame()
    {
        var (min, max) = PRange(Surf);
        int dir = _r.NextDouble() < 0.25 ? -Dir() : Dir();
        double dist = Rnd(110, 200) * K;
        double toP = P + dir * dist;
        if (toP < min || toP > max) { dir = -dir; toP = P + dir * dist; }
        toP = Math.Clamp(toP, min, max);
        int sign = Math.Sign(toP - P);
        if (sign == 0) { Enter(Idle); return; }
        SetDir(sign);
        BeginLeap(Surf, toP, Rnd(45, 65) * K, Normal(Surf), 0.7, true, false);
    }

    // ---------- movement along a surface ----------
    void MoveStep(double d)
    {
        var (min, max) = PRange(Surf);
        P += Dir() * d;
        if (P <= min) { P = min; OnEdge(true); }
        else if (P >= max) { P = max; OnEdge(false); }
    }

    void OnEdge(bool atMin)
    {
        switch (Surf)
        {
            case Surface.Floor:
                if (_wantClimb && _s.ClimbEnabled)
                {
                    var wall = atMin ? Surface.Left : Surface.Right;
                    CornerTo(wall, PRange(wall).max);
                }
                else FacingRight = !FacingRight;
                break;

            case Surface.Ceiling:
                if (_s.ClimbEnabled && _r.NextDouble() < 0.5)
                {
                    var wall = atMin ? Surface.Left : Surface.Right;
                    CornerTo(wall, PRange(wall).min);
                }
                else FacingRight = !FacingRight;
                break;

            default:
                if (atMin)
                {
                    var c = Surf == Surface.Left ? PRange(Surface.Ceiling).min : PRange(Surface.Ceiling).max;
                    CornerTo(Surface.Ceiling, c);
                }
                else if (_r.NextDouble() < 0.7)
                {
                    var f = Surf == Surface.Left ? PRange(Surface.Floor).min : PRange(Surface.Floor).max;
                    CornerTo(Surface.Floor, f);
                }
                else FacingRight = !FacingRight;
                break;
        }
    }

    void CornerTo(Surface to, double toP)
    {
        _resume = (to == Surface.Left || to == Surface.Right) ? Climb : Walk;
        _resumeDur = Rnd(4, 9);
        BeginLeap(to, toP, 0, new Vector(0, 0), 0.4, false, true);
    }

    void ReturnToFloor()
    {
        var (min, max) = PRange(Surface.Floor);
        double tp = Surf == Surface.Left ? min + Rnd(60, 200)
                  : Surf == Surface.Right ? max - Rnd(60, 200)
                  : P;
        tp = Math.Clamp(tp, min, max);
        BeginLeap(Surface.Floor, tp, 70 * K, Normal(Surf), 0.9, false, false);
    }

    // ---------- search bar obstacle ----------
    bool TryObstacleJump()
    {
        if (Surf != Surface.Floor || !_s.TaskbarMode || _cooldown > 0) return false;
        if (_obs is not Rect o) return false;

        double take = S * 0.35;
        var (min, max) = PRange(Surface.Floor);
        int dir = Dir();
        double toP;
        if (dir > 0 && P >= o.Left - take && P < o.Right) toP = o.Right + take;
        else if (dir < 0 && P <= o.Right + take && P > o.Left) toP = o.Left - take;
        else return false;

        if (toP < min || toP > max)
        {
            FacingRight = !FacingRight;   // no room to land: turn around
            _cooldown = 1;
            return true;
        }

        double arc = Math.Max(60 * K, (_b.Bottom - o.Top) + 14 * K);
        double dur = Math.Clamp(0.5 + Math.Abs(toP - P) / 700, 0.6, 1.3);
        _cooldown = 3;
        BeginLeap(Surface.Floor, toP, arc, Normal(Surface.Floor), dur, true, false);
        return true;
    }

    // ---------- leaps ----------
    void BeginLeap(Surface to, double toP, double arc, Vector arcDir, double dur,
                   bool prep, bool corner, bool fall = false)
    {
        _toS = to; _toP = toP; _arc = arc; _arcDir = arcDir;
        _flyDur = dur; _corner = corner; _fall = fall;
        if (prep) Enter(Crouch);
        else StartFlight();
    }

    void StartFlight()
    {
        _fromS = Surf; _fromP = P;
        _fromPos = WinPos(_fromS, _fromP);
        _toPos = WinPos(_toS, _toP);
        _fromAng = AngleFor(_fromS);
        _toAng = AngleFor(_toS);
        _flyT = 0;
        Enter(Leap);
    }

    void UpdateFlight(double dt)
    {
        _flyT += dt * _s.Speed / Math.Max(0.15, _flyDur);
        if (_flyT >= 1)
        {
            _flyT = 1;
            Surf = _toS;
            P = _toP;
            if (_corner) Enter(_resume, _resumeDur);
            else Enter(Land);
        }
    }

    // ---------- chase ----------
    void DoChase(double dt, double sc)
    {
        if (Surf != Surface.Floor) { Enter(Idle); return; }
        var (min, max) = PRange(Surface.Floor);
        double tx = Math.Clamp(_cursor.X, min, max);
        if (_s.TaskbarMode && _obs is Rect o && tx >= o.Left && tx <= o.Right)
        {
            double take = S * 0.35 + 6;
            tx = P < o.Left ? o.Left - take : o.Right + take;
            tx = Math.Clamp(tx, min, max);
        }
        double dx = tx - P;
        if (Math.Abs(dx) < 40 * K) { Enter(Sit, Rnd(3, 6)); return; }
        SetDir(dx > 0 ? 1 : -1);
        if (TryObstacleJump()) return;
        MoveStep(Math.Min(Math.Abs(dx), 196 * sc * dt));
    }

    // ---------- petting ----------
    Rect VisZone()
    {
        double H = FrameLibrary.NativeH * _s.Scale;
        var r = _cat;
        return Surf switch
        {
            Surface.Floor => new Rect(r.X, r.Y + r.Height - H, r.Width, H * 0.75),
            Surface.Ceiling => new Rect(r.X, r.Y + H * 0.25, r.Width, H * 0.75),
            Surface.Left => new Rect(r.X + H * 0.25, r.Y, H * 0.75, r.Height),
            _ => new Rect(r.X + r.Width - H, r.Y, H * 0.75, r.Height)
        };
    }

    void DecayLean(double dt) => Lean += (0 - Lean) * Math.Min(1, dt * 8);

    void DetectPetting(double dt)
    {
        if (!_s.PettingEnabled) _petActive = 0;
        else
        {
            bool inside = VisZone().Contains(_cursor);
            double c = (Surf == Surface.Floor || Surf == Surface.Ceiling) ? _cursor.X : _cursor.Y;
            _petWindow -= dt;
            if (inside)
            {
                double dx = c - _lastC;
                if (Math.Abs(dx) > 3)
                {
                    int dir = Math.Sign(dx);
                    if (_lastDir != 0 && dir != _lastDir) { _dirChanges++; _petWindow = 1.2; }
                    _lastDir = dir;
                    _lastC = c;
                }
            }
            else { _lastDir = 0; _lastC = c; }
            if (_petWindow <= 0) _dirChanges = 0;

            if (inside && _dirChanges >= 3) _petActive = 1.5;
            else _petActive = Math.Max(0, _petActive - dt);
        }

        if (_petActive > 0 && State != Pet) Enter(Pet);
        else if (_petActive <= 0 && State == Pet) { _dirChanges = 0; Enter(Sit, 2); }

        double target = 0;
        if (State == Pet && Surf == Surface.Floor)
            target = Math.Clamp((_cursor.X - (_cat.X + _cat.Width / 2)) / _cat.Width * 14, -6, 6);
        Lean += (target - Lean) * Math.Min(1, dt * 8);
    }

    // ---------- main update ----------
    void ClampP()
    {
        if (State == Leap) return;
        var (min, max) = PRange(Surf);
        if (max < min) return;
        P = Math.Clamp(P, min, max);
    }

    public void Update(double dt, Point cursor, Rect bounds, Rect catRect, Rect? obstacle)
    {
        _b = bounds; _cat = catRect; _cursor = cursor; _obs = obstacle;
        ClampP();
        if (_s.Paused) { ComputePose(); return; }

        _stateTime += dt;
        _animTime += dt * _s.Speed;
        _cooldown = Math.Max(0, _cooldown - dt);

        if (!_s.ClimbEnabled && Surf != Surface.Floor && !IsAirborne) ReturnToFloor();

        if (IsAirborne) DecayLean(dt); else DetectPetting(dt);

        double sc = _s.Scale * _s.Speed;
        switch (State)
        {
            case Walk:
                if (Surf == Surface.Floor && TryObstacleJump()) break;
                MoveStep(70 * (_wantClimb ? 1.5 : 1.0) * sc * dt);
                break;
            case Run:
                if (Surf == Surface.Floor && TryObstacleJump()) break;
                MoveStep(196 * sc * dt);
                break;
            case Climb:
                MoveStep(60 * sc * dt);
                break;
            case Chase:
                DoChase(dt, sc);
                break;
            case Leap:
                UpdateFlight(dt);
                break;
        }

        if (State != Leap && _stateTime >= _stateDur) StateEnded();

        ComputePose();
        UpdateFrame();
    }

    void ComputePose()
    {
        if (State == Leap)
        {
            double t = _flyT;
            double smooth = t * t * (3 - 2 * t);
            double e = _corner ? smooth : (_fall ? t * t : t);
            double bump = _arc * 4 * t * (1 - t);
            WinLeft = _fromPos.X + (_toPos.X - _fromPos.X) * e + _arcDir.X * bump;
            WinTop = _fromPos.Y + (_toPos.Y - _fromPos.Y) * e + _arcDir.Y * bump;
            Angle = LerpAngle(_fromAng, _toAng, smooth);
        }
        else
        {
            var w = WinPos(Surf, P);
            WinLeft = w.X;
            WinTop = w.Y;
            Angle = AngleFor(Surf);
        }
    }

    void UpdateFrame()
    {
        BitmapImage[] fr;
        int i;
        switch (State)
        {
            case Pet:
                fr = FrameLibrary.Get("sit");
                i = ((int)(_animTime * 1.2) % 3 == 0) ? 2 : 3;   // eyes mostly closed
                break;
            case Crouch:
                fr = FrameLibrary.Get("jump");
                i = Math.Min(1, (int)(_animTime * 6));            // preparation
                break;
            case Land:
                fr = FrameLibrary.Get("jump");
                i = 4 + Math.Min(1, (int)(_animTime * 7));        // landing
                break;
            case Leap when !_corner:
                fr = FrameLibrary.Get("jump");
                i = _flyT < 0.55 ? 2 : 3;                         // rising, then falling
                break;
            default:
            {
                var (set, fps, mode) = State switch
                {
                    Idle => ("idle", 2.5, Mode.PingPong),
                    Sit => ("sit", 1.2, Mode.PingPong),
                    Sleep => ("sleep", 1.0, Mode.PingPong),
                    Walk => ("walk", 9.0, Mode.Loop),
                    Run => ("run", 12.0, Mode.Loop),
                    Chase => ("run", 12.0, Mode.Loop),
                    Climb => ("walk", 6.0, Mode.Loop),
                    Leap => ("walk", 9.0, Mode.Loop),
                    Stretch => ("stretch", 3.5, Mode.Once),
                    Play => ("play", 6.0, Mode.Loop),
                    _ => ("sit", 1.2, Mode.Loop)
                };
                fr = FrameLibrary.Get(set);
                int n = fr.Length;
                double pos = _animTime * fps;
                if (mode == Mode.Once) i = Math.Min(n - 1, (int)pos);
                else if (mode == Mode.PingPong)
                {
                    int period = Math.Max(1, 2 * n - 2), kk = (int)pos % period;
                    i = kk < n ? kk : period - kk;
                }
                else i = (int)pos % n;
                break;
            }
        }
        CurrentFrame = fr[i];
    }
}