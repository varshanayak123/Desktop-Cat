using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media.Imaging;
using static DesktopCat.CatState;

namespace DesktopCat;

public enum CatState { Idle, Sit, Sleep, Walk, Run, Stretch, Play, Chase, Pet, Climb, Slide, Crouch, Leap, Land }
public enum Surface { Floor, Left, Right, Ceiling }

public sealed class CatSettings
{
    public bool Paused;
    public bool ChaseEnabled = true;
    public bool PettingEnabled = true;
    public bool ClimbEnabled = true;
    public bool TaskbarMode = true;
    public bool WindowsEnabled = true;
    public bool FollowActive = true;
    public double Scale = 0.7;
    public double Speed = 1.0;
}

public sealed class CatBrain
{
    enum Mode { Loop, PingPong, Once }
    sealed record Cand(WinInfo W, double Tp, double Wt);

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
    IWorld _world = null!;
    bool _wantClimb;

    // application-window perch (the cat stands on / beside a window instead of the screen)
    IntPtr _perch;
    Rect _perchRect;
    double _exposeT;
    IntPtr _lastFg;
    double _followT;

    // leap / flight
    Surface _fromS, _toS;
    double _fromP, _toP, _arc, _flyDur, _flyT, _apexT = 0.55;
    Vector _arcDir;
    Point _fromPos, _toPos;
    double _fromAng, _toAng;
    bool _corner, _fall;
    IntPtr _toPerch;
    Rect _toRaw;
    Rect? _fromLed, _toLed;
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

    Rect EffRect(Rect r)
    {
        var e = Rect.Intersect(r, _b);
        return e.IsEmpty ? r : e;
    }
    Rect? CurLed => _perch != IntPtr.Zero ? EffRect(_perchRect) : null;
    Rect? PerchRaw => _perch != IntPtr.Zero ? _perchRect : null;
    double FeetY => _perch != IntPtr.Zero ? _perchRect.Top : _b.Bottom;

    (double min, double max) PRange(Surface sf, Rect? led = null)
    {
        double h = S / 2;
        bool horiz = sf == Surface.Floor || sf == Surface.Ceiling;
        if (led is Rect r)
            return horiz ? (r.Left + h, r.Right - h) : (r.Top + h, r.Bottom - h);
        return horiz ? (_b.Left + h, _b.Right - h) : (_b.Top + h, _b.Bottom - h);
    }
    (double min, double max) PR() => PRange(Surf, CurLed);

    Point WinPos(Surface sf, double p, Rect? led = null)
    {
        double h = S / 2;
        if (led is Rect r)
        {
            return sf switch
            {
                Surface.Floor => new Point(p - h, r.Top + Pad - S),
                Surface.Left => new Point(r.Right - Pad, p - h),        // cat on a window's right side
                Surface.Right => new Point(r.Left + Pad - S, p - h),    // cat on a window's left side
                _ => new Point(p - h, r.Bottom - Pad)
            };
        }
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
            Slide => 30,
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
        var (min, max) = PR();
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
            {
                bool onWin = _perch != IntPtr.Zero;
                A(Idle, 2, () => { Flip(0.3); Enter(Idle); });
                A(Sit, 2, () => { Flip(0.3); Enter(Sit); });
                A(Walk, 3, () => { RandomDir(); Enter(Walk); });
                A(Run, 1.2, () => { RandomDir(); Enter(Run); });
                A(Stretch, 1, () => Enter(Stretch));
                A(Play, 1.5, () => Enter(Play));
                A(Crouch, 1.0, HopSame);
                if (State == Sit) A(Sleep, onWin ? 4 : 3, () => Enter(Sleep));
                if (_s.ChaseEnabled && !_cat.Contains(_cursor) && Math.Abs(_cursor.X - P) > 200)
                    A(Chase, 2, () => Enter(Chase));
                if (!onWin && _s.ClimbEnabled) A(Climb, 1.4, GoClimb);
                if (_s.WindowsEnabled)
                {
                    var cands = Gather(false);
                    if (cands.Count > 0) A(Crouch, onWin ? 1.4 : 1.1, () => JumpTo(PickCand(cands)));
                    if (onWin) A(Crouch, 0.9, LeapOffWindow);
                }
                break;
            }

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
                if (_perch != IntPtr.Zero)
                {
                    A(Slide, 2.5, () => { SetDir(1); Enter(Slide); });
                    A(Climb, 2, () => { SetDir(-1); Enter(Climb); });
                    A(Crouch, 1, LeapOffSide);
                }
                else
                {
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
                }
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
        var (min, max) = PR();
        bool nearLeft = (P - min) < (max - P);
        bool left = nearLeft ? _r.NextDouble() < 0.75 : _r.NextDouble() < 0.25;
        SetDir(left ? -1 : 1);
        Enter(Walk, 40);
        _wantClimb = true;
    }

    void HopSame()
    {
        var (min, max) = PR();
        int dir = _r.NextDouble() < 0.25 ? -Dir() : Dir();
        double dist = Rnd(110, 200) * K;
        double toP = P + dir * dist;
        if (toP < min || toP > max) { dir = -dir; toP = P + dir * dist; }
        toP = Math.Clamp(toP, min, max);
        int sign = Math.Sign(toP - P);
        if (sign == 0) { Enter(Idle); return; }
        SetDir(sign);
        BeginLeap(Surf, toP, Rnd(45, 65) * K, Normal(Surf), 0.7, true, false, false, _perch, PerchRaw);
    }

    // ---------- movement along a surface ----------
    void MoveStep(double d)
    {
        var (min, max) = PR();
        P += Dir() * d;
        if (P <= min) { P = min; OnEdge(true); }
        else if (P >= max) { P = max; OnEdge(false); }
    }

    bool SideFree(Surface wall)
    {
        var r = _perchRect;
        double H = FrameLibrary.NativeH * _s.Scale;
        if (r.Height < S * 1.6) return false;
        return wall == Surface.Left ? r.Right + H <= _b.Right : r.Left - H >= _b.Left;
    }

    void OnEdge(bool atMin)
    {
        bool onWin = _perch != IntPtr.Zero;
        switch (Surf)
        {
            case Surface.Floor:
                if (onWin)
                {
                    var wall = atMin ? Surface.Right : Surface.Left;     // window's left / right side
                    if (_s.WindowsEnabled && SideFree(wall) && _r.NextDouble() < 0.4)
                        CornerTo(wall, PRange(wall, CurLed).min, _perch, PerchRaw, Slide);
                    else FacingRight = !FacingRight;
                }
                else if (_wantClimb && _s.ClimbEnabled)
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
                if (onWin)
                {
                    if (atMin)   // reached the top of the window's side: climb back onto the title bar
                    {
                        var led = CurLed;
                        double p = Surf == Surface.Left ? PRange(Surface.Floor, led).max : PRange(Surface.Floor, led).min;
                        CornerTo(Surface.Floor, p, _perch, PerchRaw);
                    }
                    else SlideOff();
                }
                else if (atMin)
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

    void CornerTo(Surface to, double toP, IntPtr toPerch = default, Rect? toRaw = null, CatState? resume = null)
    {
        _resume = resume ?? ((to == Surface.Left || to == Surface.Right) ? Climb : Walk);
        _resumeDur = _resume == Slide ? 30 : Rnd(4, 9);
        BeginLeap(to, toP, 0, new Vector(0, 0), 0.4, false, true, false, toPerch, toRaw);
    }

    void SlideOff()
    {
        var (min, max) = PRange(Surface.Floor);
        double ax = Surf == Surface.Left ? _perchRect.Right : _perchRect.Left;
        double outDir = Surf == Surface.Left ? 1 : -1;
        double tp = Math.Clamp(ax + outDir * Rnd(60, 160), min, max);
        bool fall = (_b.Bottom - _perchRect.Bottom) > 100 * K;
        BeginLeap(Surface.Floor, tp, 30 * K, Normal(Surf), 0.6, false, false, fall);
    }

    void LeapOffSide()
    {
        var (min, max) = PRange(Surface.Floor);
        double ax = Surf == Surface.Left ? _perchRect.Right : _perchRect.Left;
        double outDir = Surf == Surface.Left ? 1 : -1;
        double tp = Math.Clamp(ax + outDir * Rnd(100, 250), min, max);
        BeginLeap(Surface.Floor, tp, 40 * K, Normal(Surf), 0.8, true, false);
    }

    void LeapOffWindow()
    {
        var (min, max) = PRange(Surface.Floor);
        double tp = Math.Clamp(P + Rnd(-250, 250), min, max);
        int sg = Math.Sign(tp - P);
        if (sg != 0) SetDir(sg);
        double drop = _b.Bottom - _perchRect.Top;
        double dur = Math.Clamp(0.5 + Math.Sqrt(Math.Max(0, drop)) / 40, 0.6, 1.3);
        BeginLeap(Surface.Floor, tp, 30 * K, new Vector(0, -1), dur, true, false, drop > 150 * K);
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

    // ---------- application windows ----------
    void TrackPerch(double dt)
    {
        if (_perch == IntPtr.Zero || State == Leap) return;
        if (!_s.WindowsEnabled) { DropFromPerch(); return; }

        var r = _world.RectOf(_perch);
        if (r is not Rect nr || nr.Width < 250 || nr.Height < 120) { DropFromPerch(); return; }

        if (Surf == Surface.Floor) P += nr.Left - _perchRect.Left;   // ride the window sideways
        else P += nr.Top - _perchRect.Top;                            // ride it up/down
        _perchRect = nr;

        if (Surf == Surface.Floor)
        {
            if (nr.Top < _b.Top + FrameLibrary.NativeH * _s.Scale + 2) { DropFromPerch(); return; }
            _exposeT -= dt;
            if (_exposeT <= 0)
            {
                _exposeT = 0.5;
                if (!_world.Exposed(_perch, P)) DropFromPerch();
            }
        }
    }

    void DropFromPerch()
    {
        var (min, max) = PRange(Surface.Floor);
        double ax = Surf == Surface.Floor ? P
                  : Surf == Surface.Left ? _perchRect.Right + S * 0.3
                  : _perchRect.Left - S * 0.3;
        double tp = Math.Clamp(ax + Rnd(-60, 60), min, max);
        BeginLeap(Surface.Floor, tp, 25 * K, new Vector(0, -1), 0.75, false, false, true);
    }

    List<Cand> Gather(bool fgOnly)
    {
        var res = new List<Cand>();
        if (!_s.WindowsEnabled || _world == null) return res;
        double feetY = FeetY;
        foreach (var w in _world.Windows)
        {
            if (!w.Perchable || w.Hwnd == _perch) continue;
            if (fgOnly && w.Hwnd != _world.Foreground) continue;
            var eff = EffRect(w.R);
            var (min, max) = PRange(Surface.Floor, eff);
            if (max - min < 30) continue;
            double rise = feetY - eff.Top;                       // positive = window is higher up
            if (rise > 420 * K || rise < -700 * K) continue;
            double tp = Math.Clamp(P + Rnd(-80, 80), min + 10, max - 10);
            if (Math.Abs(tp - P) > 650 * K) continue;
            if (Math.Abs(rise) < 25 && Math.Abs(tp - P) < 80) continue;
            if (!_world.Exposed(w.Hwnd, tp)) continue;
            res.Add(new Cand(w, tp, w.Hwnd == _world.Foreground ? 4 : 1));
        }
        return res;
    }

    Cand PickCand(List<Cand> l)
    {
        double roll = _r.NextDouble() * l.Sum(c => c.Wt);
        foreach (var c in l)
        {
            roll -= c.Wt;
            if (roll <= 0) return c;
        }
        return l[^1];
    }

    void JumpTo(Cand c)
    {
        var eff = EffRect(c.W.R);
        double rise = FeetY - eff.Top;
        int sg = Math.Sign(c.Tp - P);
        if (sg != 0) SetDir(sg);
        double dx = c.Tp - P;
        double dist = Math.Sqrt(dx * dx + rise * rise);
        double arc = Math.Max(55 * K, 0.6 * Math.Max(0, rise) + 30 * K);
        double dur = Math.Clamp(0.55 + dist / 800, 0.6, 1.7);
        BeginLeap(Surface.Floor, c.Tp, arc, new Vector(0, -1), dur, true, false, rise < -150 * K,
                  c.W.Hwnd, c.W.R);
    }

    void FollowCheck(double dt)
    {
        if (!_s.FollowActive || !_s.WindowsEnabled) return;
        var fg = _world.Foreground;
        if (fg != _lastFg)
        {
            _lastFg = fg;
            if (_r.NextDouble() < 0.6) _followT = Rnd(2, 5);
        }
        if (_followT > 0)
        {
            _followT -= dt;
            if (_followT <= 0 && Surf == Surface.Floor && State is Idle or Sit or Walk or Stretch or Play)
            {
                var c = Gather(true);
                if (c.Count > 0) JumpTo(c[0]);
            }
        }
    }

    // ---------- search bar obstacle ----------
    bool TryObstacleJump()
    {
        if (Surf != Surface.Floor || _perch != IntPtr.Zero || !_s.TaskbarMode || _cooldown > 0) return false;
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
            FacingRight = !FacingRight;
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
                   bool prep, bool corner, bool fall = false,
                   IntPtr toPerch = default, Rect? toRaw = null)
    {
        _toS = to; _toP = toP; _arc = arc; _arcDir = arcDir;
        _flyDur = dur; _corner = corner; _fall = fall;
        _toPerch = toPerch; _toRaw = toRaw ?? default;
        if (prep) Enter(Crouch);
        else StartFlight();
    }

    void UpdateFlightTarget()
    {
        if (_toPerch != IntPtr.Zero)
        {
            var r = _world.RectOf(_toPerch);
            if (r is Rect nr) _toRaw = nr;
            else { _toPerch = IntPtr.Zero; _toS = Surface.Floor; }   // target window vanished: land on the floor
        }
        _toLed = _toPerch != IntPtr.Zero ? EffRect(_toRaw) : null;
        var (min, max) = PRange(_toS, _toLed);
        if (max >= min) _toP = Math.Clamp(_toP, min, max);
        _toPos = WinPos(_toS, _toP, _toLed);
    }

    void StartFlight()
    {
        _fromS = Surf; _fromP = P;
        _fromLed = CurLed;
        _fromPos = WinPos(_fromS, _fromP, _fromLed);
        _fromAng = AngleFor(_fromS);
        _toAng = AngleFor(_toS);
        UpdateFlightTarget();
        _toAng = AngleFor(_toS);

        double rise = _fromPos.Y - _toPos.Y;
        _apexT = (_arc > 1 && _arcDir.Y < 0)
            ? Math.Clamp(0.5 + rise / (8 * _arc), 0.5, 0.95)
            : 0.55;
        _flyT = 0;
        Enter(Leap);
    }

    void UpdateFlight(double dt)
    {
        UpdateFlightTarget();
        _flyT += dt * _s.Speed / Math.Max(0.15, _flyDur);
        if (_flyT >= 1)
        {
            _flyT = 1;
            Surf = _toS;
            P = _toP;
            _perch = _toPerch;
            if (_perch != IntPtr.Zero) _perchRect = _toRaw;
            if (_corner) Enter(_resume, _resumeDur);
            else Enter(Land);
        }
    }

    // ---------- chase ----------
    void DoChase(double dt, double sc)
    {
        if (Surf != Surface.Floor) { Enter(Idle); return; }
        var (min, max) = PR();
        double tx = Math.Clamp(_cursor.X, min, max);
        if (_perch == IntPtr.Zero && _s.TaskbarMode && _obs is Rect o && tx >= o.Left && tx <= o.Right)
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
        var (min, max) = PR();
        if (max < min) return;
        P = Math.Clamp(P, min, max);
    }

    public void Update(double dt, Point cursor, Rect bounds, Rect catRect, Rect? obstacle, IWorld world)
    {
        _b = bounds; _cat = catRect; _cursor = cursor; _obs = obstacle; _world = world;

        TrackPerch(dt);
        ClampP();
        if (_s.Paused) { ComputePose(); return; }

        _stateTime += dt;
        _animTime += dt * _s.Speed;
        _cooldown = Math.Max(0, _cooldown - dt);

        if (!_s.ClimbEnabled && Surf != Surface.Floor && _perch == IntPtr.Zero && !IsAirborne)
            ReturnToFloor();

        if (IsAirborne) DecayLean(dt); else DetectPetting(dt);
        if (!IsAirborne) FollowCheck(dt);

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
            case Slide:
                MoveStep((50 + 260 * Math.Min(1, _stateTime / 1.0)) * sc * dt);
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
            var w = WinPos(Surf, P, CurLed);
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
            case Slide:
                fr = FrameLibrary.Get("jump");
                i = 3;                                            // paws out, sliding
                break;
            case Leap when !_corner:
                fr = FrameLibrary.Get("jump");
                i = _flyT < _apexT ? 2 : 3;                       // rising, then falling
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