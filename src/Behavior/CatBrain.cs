using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media.Imaging;
using static DesktopCat.CatState;

namespace DesktopCat;

public enum CatState
{
    Idle, Sit, Sleep, Walk, Run, Stretch, Play, Chase, Pet, Climb, Slide,
    Crouch, Leap, Land, Settle, Wake, Hunt, Yawn
}
public enum Surface { Floor, Left, Right, Ceiling }
public enum Mood { Happy, Sleepy, Curious, Playful, Hungry, Affectionate, Angry, Bored }
public enum Personality { Balanced, Playful, Lazy, Affectionate, Curious }

public sealed class CatSettings
{
    public bool Paused;
    public bool ChaseEnabled = true;
    public bool PettingEnabled = true;
    public bool ClimbEnabled = true;
    public bool TaskbarMode = true;
    public bool WindowsEnabled = true;
    public bool FollowActive = true;
    public bool SoundEnabled = true;
    public bool StartleEnabled = true;
    public bool HeartsEnabled = true;
    public bool ToysEnabled = true;

    // companion features
    public bool StudyMode;
    public bool BreakReminder = true;
    public bool NightMode = true;
    public bool BatteryAware = true;
    public bool CodingCompanion = true;

    public Personality Personality = Personality.Balanced;
    public double Scale = 0.7;
    public double Speed = 1.0;
}

public sealed class CatBrain
{
    enum Mode { Loop, PingPong, Once }
    sealed record Cand(WinInfo W, double Tp, double Wt);

    readonly Random _r = new();
    readonly CatSettings _s;
    readonly Friendship _fr;
    readonly Companion _comp;

    public CatState State { get; private set; }
    public Surface Surf { get; private set; } = Surface.Floor;
    public double P { get; private set; } = 300;
    public bool FacingRight { get; private set; } = true;
    public double WinLeft { get; private set; }
    public double WinTop { get; private set; }
    public double Angle { get; private set; }
    public double Lean { get; private set; }
    public BitmapImage CurrentFrame { get; private set; } = null!;

    public Mood Mood { get; private set; } = Mood.Happy;
    public string? Bubble { get; private set; }
    public double WiggleDeg { get; private set; }

    public double PurrTarget =>
        _s.StudyMode ? 0.0
        : (State == Pet || _purrTail > 0) ? 1.0
        : ((Mood == Mood.Happy && (State is Sit or Idle)) ? 0.25 : 0.0);

    public bool TryTakeHeart()
    {
        if (_heartQueue <= 0) return false;
        _heartQueue--;
        return true;
    }

    public bool TryTakeZ()
    {
        if (_zQueue <= 0) return false;
        _zQueue--;
        return true;
    }

    public void Feed()
    {
        _hunger = 0;
        _happyBoost = 1;
        _anger = Math.Max(0, _anger - 0.3);
        _heartQueue = Math.Min(6, _heartQueue + 4);
        SetMood(Mood.Happy);
        if (_clock >= _nextFeedXp) { _fr.Add(5); _nextFeedXp = _clock + 120; }
    }

    public string MoodInfo() =>
        $"Mood: {Mood}\nEnergy: {_energy:P0}\nHunger: {_hunger:P0}\nBoredom: {_boredom:P0}\n" +
        $"Wants attention: {_affNeed:P0}\nAnger: {_anger:P0}";

    int Lv => _fr.Level;
    bool Night => _s.NightMode && _comp.IsNight;
    bool OnCodingPerch => _perch != IntPtr.Zero && _perch == _codingHwnd;

    double _stateTime, _stateDur, _animTime, _cooldown, _clock, _nextFeedXp;
    Rect _b = new(0, 0, 1920, 1080), _cat;
    Point _cursor;
    Rect? _obs;
    IWorld _world = null!;
    Toys _toys = null!;
    bool _wantClimb;

    IntPtr _perch;
    Rect _perchRect;
    double _exposeT;
    IntPtr _lastFg;
    double _followT;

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

    double _lastC, _petWindow, _petActive;
    int _lastDir, _dirChanges;
    double _petLevel, _purrTail, _heartAcc;
    int _heartQueue;

    double _zAcc;
    int _zQueue;

    Point _prevCursor;
    bool _haveCursor;
    double _cursorSpeed, _startleCd;

    double _energy = 1, _hunger = 0.2, _boredom = 0.2, _affNeed = 0.3, _anger = 0, _happyBoost = 0.3;
    double _moodT, _moodAge, _moodHeartT, _wig;
    bool _clockWalk;
    double _clockP;

    bool _huntFly, _swat, _pounced;
    double _huntUntil, _pounceCd;

    // companion features
    IntPtr _codingHwnd;
    double _codeT, _breakUntil;

    public CatBrain(CatSettings s, Friendship fr, Companion comp)
    {
        _s = s;
        _fr = fr;
        _comp = comp;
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
                Surface.Left => new Point(r.Right - Pad, p - h),
                Surface.Right => new Point(r.Left + Pad - S, p - h),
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

    // ---------- needs, mood ----------
    (double energyRate, double boredRate, double affRate, double curiousBias, double playBias, double affBias) Pers =>
        _s.Personality switch
        {
            Personality.Playful => (0.8, 1.4, 1.0, 0.0, 0.35, 0.0),
            Personality.Lazy => (1.6, 0.7, 1.0, 0.0, -0.2, 0.0),
            Personality.Affectionate => (1.0, 1.0, 1.5, 0.0, 0.0, 0.3),
            Personality.Curious => (1.0, 1.0, 1.0, 0.4, 0.0, 0.0),
            _ => (1.0, 1.0, 1.0, 0.0, 0.0, 0.0)
        };

    void SetMood(Mood m)
    {
        Mood = m;
        _moodAge = 0;
        _moodT = 4;
    }

    void UpdateDrives(double dt)
    {
        var p = Pers;
        bool asleep = State is Sleep or Settle;
        bool lively = State is Play or Run or Chase or Pet or Crouch or Leap or Climb or Slide or Hunt;

        _energy = asleep ? Math.Min(1, _energy + dt / 90)
                         : Math.Max(0, _energy - dt / 1500 * p.energyRate * (Night ? 2.5 : 1.0));
        _hunger = Math.Min(1, _hunger + dt / 1200);
        _boredom = lively ? Math.Max(0, _boredom - dt / 20)
                          : Math.Min(1, _boredom + dt / 300 * p.boredRate);
        _affNeed = Math.Min(1, _affNeed + dt / 900 * p.affRate * (1 + 0.12 * (Lv - 1)));
        if (State == Pet) _affNeed = Math.Max(0, _affNeed - dt / 8);
        _anger = Math.Max(0, _anger - dt / 150);
        _happyBoost = Math.Max(0, _happyBoost - dt / 90);
    }

    void UpdateMood(double dt)
    {
        _moodAge += dt;
        _moodT -= dt;
        if (_moodT > 0) return;
        _moodT = 4;

        var p = Pers;
        var sc = new Dictionary<Mood, double>
        {
            [Mood.Angry] = _anger * 2.0,
            [Mood.Sleepy] = (1 - _energy) * 1.5 + (Night ? 0.9 : 0.0),
            [Mood.Hungry] = _hunger * 1.6,
            [Mood.Bored] = _boredom * 1.3,
            [Mood.Affectionate] = _affNeed * 1.2 + p.affBias + 0.06 * (Lv - 1),
            [Mood.Curious] = 0.35 + p.curiousBias,
            [Mood.Playful] = 0.35 + 0.3 * _energy + p.playBias,
            [Mood.Happy] = 0.4 + _happyBoost * 0.8 + (1 - _hunger) * 0.2
        };
        var best = sc.OrderByDescending(k => k.Value).First();
        double cur = sc[Mood];
        if (best.Key != Mood &&
            (best.Value > cur + 0.25 || _moodAge > 45 || (best.Key == Mood.Angry && best.Value > 0.9)))
            SetMood(best.Key);
    }

    double MoodMul(CatState st)
    {
        if (st == Hunt)
            return Mood switch
            {
                Mood.Playful => 3.0, Mood.Bored => 3.0, Mood.Curious => 2.0, Mood.Happy => 1.5,
                Mood.Affectionate => 0.8, Mood.Hungry => 0.5, Mood.Sleepy => 0.2, Mood.Angry => 0.0,
                _ => 1.0
            };

        switch (Mood)
        {
            case Mood.Happy:
                return st switch { Play => 1.5, Crouch => 2.0, Run => 1.3, Sit => 0.7, _ => 1.0 };
            case Mood.Sleepy:
                return st switch
                {
                    Sleep => 5.0, Sit => 2.5, Idle => 1.2, Stretch => 1.2, Walk => 0.4, Run => 0.2,
                    Play => 0.3, Climb => 0.3, Crouch => 0.4, _ => 1.0
                };
            case Mood.Curious:
                return st switch { Chase => 3.0, Walk => 1.3, _ => 1.0 };
            case Mood.Playful:
                return st switch { Play => 2.5, Run => 2.0, Crouch => 1.8, Climb => 1.5, Sit => 0.6, _ => 1.0 };
            case Mood.Hungry:
                return st switch { Idle => 1.5, Sit => 1.5, Walk => 0.8, Play => 0.5, Run => 0.6, _ => 1.0 };
            case Mood.Affectionate:
                return st switch { Chase => 3.0, Sit => 1.5, _ => 1.0 };
            case Mood.Angry:
                return st switch
                {
                    Idle => 2.0, Sit => 1.5, Run => 0.5, Play => 0.2, Climb => 0.5, Chase => 0.0, _ => 1.0
                };
            case Mood.Bored:
                return st switch
                {
                    Play => 3.0, Crouch => 2.0, Run => 1.5, Climb => 2.0, Stretch => 1.5, Idle => 0.5, _ => 1.0
                };
            default:
                return 1.0;
        }
    }

    // night / coding / low battery make her calmer
    double CompMul(CatState st)
    {
        double m = 1.0;
        if (Night)
            m *= st switch { Run => 0.3, Play => 0.4, Crouch => 0.5, Climb => 0.4, Hunt => 0.4, _ => 1.0 };
        if (OnCodingPerch)
            m *= st switch
            {
                Run => 0.3, Play => 0.3, Hunt => 0.3, Climb => 0.0, Crouch => 0.5,
                Sit => 1.8, Idle => 1.5, Sleep => 1.5, _ => 1.0
            };
        if (_s.BatteryAware && _comp.BatteryLow)
            m *= st switch { Idle => 1.5, Sit => 1.5, Run => 0.4, Play => 0.5, _ => 1.0 };
        return m;
    }

    double Mul(CatState st) => MoodMul(st) * CompMul(st);

    void UpdateBubble()
    {
        string? b = null;
        bool calm = State != Sleep && State != Settle && State != Pet && !IsAirborne;
        if (_s.StudyMode) b = null;
        else if (_clock < _breakUntil && calm) b = "\u2615";                         // coffee: take a break
        else if (_s.BatteryAware && _comp.BatteryLow && calm) b = "\U0001F50B";      // low battery
        else if (calm)
        {
            if (Mood == Mood.Hungry) b = "\U0001F41F";
            else if (Mood == Mood.Angry) b = "\U0001F4A2";
            else if (Mood == Mood.Curious && State == Chase) b = "?";
        }
        Bubble = b;
    }

    void MoodExtras(double dt)
    {
        if (_s.HeartsEnabled && !_s.StudyMode)
        {
            bool nearCursor = (_cursor - new Point(_cat.X + _cat.Width / 2, _cat.Y + _cat.Height / 2)).Length < 160;
            bool happyIdle = Mood == Mood.Happy && (State is Sit or Idle);
            bool lovingNear = nearCursor && State == Sit && (Mood == Mood.Affectionate || Lv >= 6);
            if (happyIdle || lovingNear)
            {
                _moodHeartT += dt;
                if (_moodHeartT > (lovingNear ? 6 : 9)) { _moodHeartT = 0; _heartQueue = Math.Min(6, _heartQueue + 1); }
            }
            else _moodHeartT = 0;
        }

        double target = (Mood == Mood.Angry && (State is Idle or Sit)) ? 1 : 0;
        _wig += (target - _wig) * Math.Min(1, dt * 6);
        WiggleDeg = _wig * 3.5 * Math.Sin(_clock * 18);
    }

    void Celebrate()
    {
        _heartQueue = 6;
        _happyBoost = 1;
        _anger = 0;
        SetMood(Mood.Happy);
        if (!IsAirborne && State != Sleep && State != Pet)
            BeginLeap(Surf, P, 34 * K, Normal(Surf), 0.5, true, false, false, _perch, PerchRaw);
    }

    // ---------- companion features ----------
    void StartBreakNudge()
    {
        if (_s.StudyMode) return;
        _breakUntil = _clock + 25;
        if (State is Sleep or Settle) { Enter(Wake); return; }
        if (!IsAirborne && Surf == Surface.Floor) Enter(Chase, 20);   // walks over to your cursor
    }

    void Welcome()
    {
        if (_s.StudyMode) return;
        _fr.Add(2);
        _heartQueue = Math.Min(6, _heartQueue + 4);
        _happyBoost = 1;
        SetMood(Mood.Happy);
        if (State is Sleep or Settle) { Enter(Wake); return; }
        if (!IsAirborne && Surf == Surface.Floor) Enter(Chase, 12);   // runs to greet you
    }

    void StudyTick()
    {
        _heartQueue = 0;
        if (State == Pet) { Enter(Sit, 1); return; }
        if (IsAirborne || State is Sleep or Settle) return;

        if (Surf != Surface.Floor)
        {
            if (_perch != IntPtr.Zero) DropFromPerch();
            else ReturnToFloor();
            return;
        }
        if (State == Walk && _clockWalk) return;
        if (_perch != IntPtr.Zero) { Enter(Settle); return; }        // already on a window: sleep there

        var (_, max) = PRange(Surface.Floor);
        _clockP = max;
        if (Math.Abs(P - _clockP) < 60 * K) { Enter(Settle); return; }
        SetDir(_clockP > P ? 1 : -1);
        Enter(Walk, 90);
        _clockWalk = true;
    }

    void CodingCheck(double dt)
    {
        if (!_s.CodingCompanion || !_s.WindowsEnabled || _s.StudyMode) return;
        var hw = _comp.CodingHwnd;
        if (hw == IntPtr.Zero || _perch == hw) { _codeT = 0; return; }

        _codeT += dt;
        if (_codeT < 6) return;
        if (Surf != Surface.Floor || State is Sleep or Settle or Pet) return;

        var m = Gather(true).FirstOrDefault(x => x.W.Hwnd == hw);
        if (m != null)
        {
            _codingHwnd = hw;
            _codeT = 0;
            JumpTo(m);
        }
    }

    // ---------- states ----------
    void Enter(CatState st, double? dur = null)
    {
        State = st;
        _stateTime = 0;
        _animTime = 0;
        _wantClimb = false;
        _clockWalk = false;
        double sp = Math.Max(0.2, _s.Speed);
        _stateDur = dur ?? st switch
        {
            Idle => Rnd(2, 5),
            Sit => Rnd(4, 9),
            Sleep => _s.StudyMode ? 1e9 : (_perch != IntPtr.Zero ? Rnd(20, 40) : Rnd(12, 30)),
            Walk => Rnd(3, 8),
            Run => Rnd(2, 4),
            Stretch => 5 / (3.5 * sp) + 0.8,
            Play => Rnd(3, 5),
            Chase => 8,
            Hunt => 14,
            Climb => Rnd(5, 10),
            Slide => 30,
            Crouch => 2 / (6 * sp) + 0.1,
            Land => 2 / (7 * sp) + 0.15,
            Settle => 4 / (2.5 * sp) + 0.3,
            Wake => 4 / (2.5 * sp) + 0.4,
            Yawn => 6 / (4 * sp) + 0.3,
            _ => 1e9
        };
    }

    void StateEnded()
    {
        if (State == Crouch) StartFlight();
        else if (State == Settle) Enter(Sleep);
        else if (State == Wake) Enter(Lv >= 4 ? Yawn : Stretch);
        else if (State == Yawn) Enter(Stretch);
        else if (State == Play && _swat)
        {
            _swat = false;
            if (_toys.YarnAlive && _clock < _huntUntil && Surf == Surface.Floor && _perch == IntPtr.Zero)
            {
                _huntFly = false;
                Enter(Hunt, _huntUntil - _clock);
            }
            else Next();
        }
        else Next();
    }

    void RandomDir()
    {
        var (min, max) = PR();
        if (P < min + 120 * K) SetDir(1);
        else if (P > max - 120 * K) SetDir(-1);
        else SetDir(_r.Next(2) == 0 ? 1 : -1);
    }

    void SleepOrGoToClock()
    {
        if (Mood == Mood.Sleepy && _perch == IntPtr.Zero && Surf == Surface.Floor)
        {
            var (_, max) = PRange(Surface.Floor);
            _clockP = max;
            if (Math.Abs(P - _clockP) > 60 * K)
            {
                SetDir(_clockP > P ? 1 : -1);
                Enter(Walk, 90);
                _clockWalk = true;
                return;
            }
        }
        Enter(Settle);
    }

    void Next()
    {
        if (State == Sleep) { Enter(Wake); return; }

        var o = new List<(Action act, double w)>();
        void A(CatState st, double w, Action a)
        {
            if (st == State && st != Climb) return;
            w *= Mul(st);
            if (w > 0) o.Add((a, w));
        }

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
                if (State == Sit) A(Sleep, onWin ? 4 : 3, SleepOrGoToClock);
                double chaseMin = ((Mood == Mood.Curious || Mood == Mood.Affectionate) ? 120 : 200)
                                  * (Lv >= 5 ? 0.7 : 1.0);
                if (_s.ChaseEnabled && !_cat.Contains(_cursor) && Math.Abs(_cursor.X - P) > chaseMin)
                    A(Chase, 2 * (Lv < 2 ? 0.3 : 1.0), () => Enter(Chase));
                if (!onWin && _s.ClimbEnabled) A(Climb, 1.4, GoClimb);
                if (!onWin)
                {
                    if (_toys.FlyAlive) A(Hunt, 3, () => StartHunt(true));
                    if (_toys.YarnAlive) A(Hunt, 3, () => StartHunt(false));
                }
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
                if (State == Sit) A(Sleep, 3, () => Enter(Settle));
                A(Crouch, 1.2, () =>
                {
                    var (min, max) = PRange(Surface.Floor);
                    double tp = Math.Clamp(P + Rnd(-250, 250), min, max);
                    BeginLeap(Surface.Floor, tp, 0, new Vector(0, 0), Rnd(0.8, 1.1), true, false, true);
                });
                break;

            default:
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

    // ---------- toys: butterfly and yarn ball ----------
    void StartHunt(bool fly)
    {
        _huntFly = fly;
        double d = fly ? 14 : 28;
        _huntUntil = _clock + d;
        _swat = false;
        Enter(Hunt, d);
    }

    void DoHunt(double dt, double sc)
    {
        if (Surf != Surface.Floor || _perch != IntPtr.Zero) { Enter(Idle); return; }
        var (min, max) = PR();

        if (_huntFly)
        {
            if (!_toys.FlyAlive) { Enter(Sit, 2); return; }
            double tx = Math.Clamp(_toys.FlyPos.X, min, max);
            double dx = tx - P;
            double reach = FeetY - _toys.FlyPos.Y;

            if (Math.Abs(dx) < 80 * K)
            {
                if (reach < 260 * K && _pounceCd <= 0) { Pounce(); return; }
                SetDir(dx >= 0 ? 1 : -1);
                Enter(Sit, Rnd(2, 4));
                return;
            }
            SetDir(dx >= 0 ? 1 : -1);
            if (TryObstacleJump()) return;
            MoveStep(Math.Min(Math.Abs(dx), 196 * sc * dt));
        }
        else
        {
            if (!_toys.YarnAlive) { Enter(Sit, 2); return; }
            double tx = Math.Clamp(_toys.YarnX, min, max);
            double dx = tx - P;
            if (Math.Abs(dx) < 42 * K)
            {
                int sg = dx >= 0 ? 1 : -1;
                SetDir(sg);
                _toys.Bat(sg * Rnd(220, 460) * K);
                _fr.Add(0.4);
                Enter(Play, 0.7);
                _swat = true;
                return;
            }
            SetDir(dx >= 0 ? 1 : -1);
            if (TryObstacleJump()) return;
            MoveStep(Math.Min(Math.Abs(dx), 196 * sc * dt));
        }
    }

    void Pounce()
    {
        var (min, max) = PR();
        double dx = _toys.FlyPos.X - P;
        int sg = Math.Sign(dx);
        if (sg == 0) sg = Dir();
        SetDir(sg);
        double dist = Math.Min(Math.Abs(dx) + Rnd(-20, 40) * K, 160 * K);
        double toP = Math.Clamp(P + sg * dist, min, max);
        double h = Math.Clamp(FeetY - _toys.FlyPos.Y, 60 * K, 260 * K);
        _pounceCd = 3;
        BeginLeap(Surface.Floor, toP, Math.Max(90 * K, h * 0.9), Normal(Surface.Floor), 0.75, true, false);
        _pounced = true;
    }

    void PounceOutcome()
    {
        var c = new Point(WinLeft + S / 2, WinTop + S / 2);
        bool close = _toys.FlyAlive &&
                     Math.Abs(_toys.FlyPos.X - c.X) < 95 * K &&
                     Math.Abs(_toys.FlyPos.Y - c.Y) < 120 * K;
        double chance = 0.5 + (Lv >= 5 ? 0.2 : 0.0);
        if (close && _r.NextDouble() < chance)
        {
            _toys.Catch();
            _fr.Add(4);
            _happyBoost = 1;
            _boredom = Math.Max(0, _boredom - 0.4);
            _heartQueue = Math.Min(6, _heartQueue + 3);
        }
        else _toys.Scare();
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
                    var wall = atMin ? Surface.Right : Surface.Left;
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
                    if (atMin)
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

        if (Surf == Surface.Floor) P += nr.Left - _perchRect.Left;
        else P += nr.Top - _perchRect.Top;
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
            double rise = feetY - eff.Top;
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
        if (!_s.FollowActive || !_s.WindowsEnabled || _s.StudyMode) return;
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
        _pounced = false;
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
            else { _toPerch = IntPtr.Zero; _toS = Surface.Floor; }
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
        if (_pounced && _flyT >= 0.5) { _pounced = false; PounceOutcome(); }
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
        double stop = (Mood == Mood.Affectionate ? 22 : (Lv >= 5 ? 28 : 40)) * K;
        if (Math.Abs(dx) < stop) { Enter(Sit, Rnd(3, 6)); return; }
        SetDir(dx > 0 ? 1 : -1);
        if (TryObstacleJump()) return;
        MoveStep(Math.Min(Math.Abs(dx), 196 * sc * dt));
    }

    // ---------- startle ----------
    void UpdateStartle(double dt)
    {
        if (!_haveCursor) { _prevCursor = _cursor; _haveCursor = true; }
        double inst = dt > 0.001 ? (_cursor - _prevCursor).Length / dt : 0;
        _prevCursor = _cursor;
        _cursorSpeed = 0.5 * _cursorSpeed + 0.5 * inst;
        _startleCd = Math.Max(0, _startleCd - dt);

        if (!_s.StartleEnabled || _s.StudyMode || _startleCd > 0 || IsAirborne || State == Pet) return;
        if (_cursorSpeed < (Lv <= 1 ? 2200 : 3200)) return;

        var c = new Point(_cat.X + _cat.Width / 2, _cat.Y + _cat.Height / 2);
        if ((c - _cursor).Length > 320) return;

        if (_r.NextDouble() < 0.5) { _startleCd = 4; return; }
        _startleCd = 10;
        _anger = Math.Min(1, _anger + 0.35);

        double along = (Surf == Surface.Floor || Surf == Surface.Ceiling) ? _cursor.X : _cursor.Y;
        int toward = Math.Sign(along - P);
        if (toward == 0) toward = 1;
        SetDir(toward);
        var (min, max) = PR();
        double toP = Math.Clamp(P - toward * Rnd(60, 90) * K, min, max);
        BeginLeap(Surf, toP, Rnd(26, 34) * K, Normal(Surf), 0.38, false, false, false, _perch, PerchRaw);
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
        int need = Lv <= 1 ? 4 : 3;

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

            if (inside && _dirChanges >= need) _petActive = 1.5;
            else _petActive = Math.Max(0, _petActive - dt);
        }

        if (_petActive > 0 && State != Pet)
        {
            Enter(Pet);
            if (_s.HeartsEnabled) _heartQueue = Math.Min(6, _heartQueue + 2);
        }
        else if (_petActive <= 0 && State == Pet)
        {
            _dirChanges = 0;
            _happyBoost = 1;
            _anger = Math.Max(0, _anger - 0.15);
            Enter(Sit, 2.5);
        }

        if (State == Pet)
        {
            _fr.PetSecond(dt);
            _petLevel = Math.Min(1, _petLevel + dt / 4);
            if (_s.HeartsEnabled)
            {
                _heartAcc += dt * (1.0 + 1.5 * _petLevel) * (Lv >= 5 ? 1.5 : 1.0);
                if (_heartAcc >= 1) { _heartAcc -= 1; _heartQueue = Math.Min(6, _heartQueue + 1); }
            }
        }
        else _petLevel = Math.Max(0, _petLevel - dt / 3);

        double target = 0;
        if (State == Pet && Surf == Surface.Floor)
            target = Math.Clamp((_cursor.X - (_cat.X + _cat.Width / 2)) / _cat.Width * 14, -6, 6)
                     * (0.6 + 0.4 * _petLevel) * (Lv >= 3 ? 1.3 : 1.0);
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

    public void Update(double dt, Point cursor, Rect bounds, Rect catRect, Rect? obstacle,
                       IWorld world, Toys toys)
    {
        _b = bounds; _cat = catRect; _cursor = cursor; _obs = obstacle; _world = world; _toys = toys;

        TrackPerch(dt);
        ClampP();
        if (_s.Paused) { ComputePose(); return; }

        _clock += dt;
        _stateTime += dt;
        _animTime += dt * _s.Speed;
        _cooldown = Math.Max(0, _cooldown - dt);
        _pounceCd = Math.Max(0, _pounceCd - dt);
        _purrTail = State == Pet ? 2.5 : Math.Max(0, _purrTail - dt);

        _fr.Tick(dt);
        if (_fr.TakeLeveledUp()) Celebrate();

        // companion events
        if (_comp.TakePluggedIn() && !_s.StudyMode)
        {
            _heartQueue = Math.Min(6, _heartQueue + 3);
            _happyBoost = 1;
        }
        if (_comp.TakeBreak()) StartBreakNudge();
        if (_comp.TakeWelcome()) Welcome();

        if (_s.StudyMode) StudyTick();
        else if (State == Sleep && _stateDur > 1e8) _stateDur = _stateTime + 2;   // study mode ended: wake up soon

        if (State == Sleep)
        {
            _zAcc += dt;
            if (_zAcc >= 1.8) { _zAcc = 0; _zQueue = Math.Min(4, _zQueue + 1); }
        }
        else _zAcc = 0;

        UpdateDrives(dt);
        UpdateMood(dt);
        UpdateBubble();
        MoodExtras(dt);

        if (!_s.ClimbEnabled && Surf != Surface.Floor && _perch == IntPtr.Zero && !IsAirborne)
            ReturnToFloor();

        UpdateStartle(dt);
        if (IsAirborne || _s.StudyMode) DecayLean(dt); else DetectPetting(dt);
        if (!IsAirborne)
        {
            FollowCheck(dt);
            CodingCheck(dt);
        }

        double sc = _s.Scale * _s.Speed;
        switch (State)
        {
            case Walk:
                if (_clockWalk)
                {
                    double cdx = _clockP - P;
                    if (Math.Abs(cdx) < 12 * K) { Enter(Settle); break; }
                    SetDir(cdx > 0 ? 1 : -1);
                    if (Surf == Surface.Floor && TryObstacleJump()) break;
                    MoveStep(Math.Min(Math.Abs(cdx), 70 * 1.3 * sc * dt));
                    break;
                }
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
            case Hunt:
                DoHunt(dt, sc);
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
                i = ((int)(_animTime * 1.2) % 3 == 0) ? 2 : 3;
                break;
            case Settle:
                fr = FrameLibrary.Get("sit");
                i = Math.Min(3, (int)(_animTime * 2.5));
                break;
            case Wake:
                fr = FrameLibrary.Get("sit");
                i = Math.Max(0, 3 - (int)(_animTime * 2.5));
                break;
            case Yawn:
                fr = ExtraCatFrames.Get("yawn", 6);
                i = Math.Min(5, (int)(_animTime * 4));
                break;
            case Crouch:
                fr = FrameLibrary.Get("jump");
                i = Math.Min(1, (int)(_animTime * 6));
                break;
            case Land:
                fr = FrameLibrary.Get("jump");
                i = 4 + Math.Min(1, (int)(_animTime * 7));
                break;
            case Slide:
                fr = FrameLibrary.Get("jump");
                i = 3;
                break;
            case Leap when !_corner:
                fr = FrameLibrary.Get("jump");
                i = _flyT < _apexT ? 2 : 3;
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
                    Hunt => ("run", 12.0, Mode.Loop),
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