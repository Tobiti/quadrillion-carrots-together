namespace Qcmp;

/// <summary>
/// What another player's tool does: whether it runs, when it hits, and with a carrot or without. Their game says so in one byte next
/// to their position, 20 times a second (PlayerState.Work). And how loud that is from here. No game calls: harness/avatarcheck compiles
/// this file.
/// </summary>
internal sealed class ToolWork
{
    private const byte Runs = 128, Carrot = 64, Counts = 63;

    /// <summary>hits: how many there were, which is sent round and round: what a lost packet said is in the next one. And a PC that counts
    /// however fast makes no more noise here than one hit for each packet.</summary>
    public static byte Pack(bool runs, bool carrot, int hits) => (byte)((runs ? Runs : 0) | (carrot ? Carrot : 0) | hits & Counts);

    /// <summary>So long without a word, and it stops here: they load, have a bad connection or are gone. Seconds.</summary>
    public const float Silence = 0.7f;

    /// <summary>Faster than this nobody sees single blows, and the arm moves as it likes. A second.</summary>
    private const float MostBlows = 3.5f;

    public bool Running;
    /// <summary>In this frame.</summary>
    public bool Hit;
    public bool WithCarrot;
    /// <summary>Since it last ran or hit, seconds.</summary>
    public float Idle = 99;
    /// <summary>How much of the time from one blow to the next has passed (AvatarMover.Step), below 0: not known.</summary>
    public float Swing = -1;

    private byte _last;
    private ushort _seq;
    private bool _known;
    private float _silent, _since;

    /// <summary>Every frame. seq, work: what they said last. blows: how many a second this tool strikes, 0 if it doesn't, below 0 if it is held
    /// still. lift: how long from the start to the first of them, as a part of the time between two.</summary>
    public void Step(ushort seq, byte work, float blows, float lift, float dt)
    {
        bool heard = _silent < Silence, ran = Running;
        _silent = _known && seq == _seq ? _silent + dt : 0;
        Running = _silent < Silence && (work & Runs) != 0;
        Hit = _known && heard && (work - _last & Counts) != 0;
        WithCarrot = (work & Carrot) != 0;
        (_known, _seq, _last) = (true, seq, work);
        Idle = Running || Hit ? 0 : Idle + dt;
        _since = Hit ? 0 : Running && !ran ? 1 - lift : _since + blows * dt;
        _since -= MathF.Floor(_since);
        Swing = !Running || blows is 0 or > MostBlows ? -1 : blows < 0 ? AvatarPose.Level : _since;
    }

    // ---------------------------------------------------------------- how loud

    /// <summary>From here on nothing is heard, metres.</summary>
    public const float Far = 35;
    private const float Near = 3, Loudest = 0.6f;
    /// <summary>So many are heard at once: the nearest.</summary>
    public const int Most = 4;

    /// <summary>1 would be as loud as one's own.</summary>
    public static float Loudness(float metres)
    {
        float k = Math.Clamp((Far - metres) / (Far - Near), 0, 1);
        return Loudest * k * k;
    }

    /// <summary>Several at once, each a little quieter. nearer: how many of them are nearer than this one.</summary>
    public static float Among(int nearer, int all) => nearer >= Most ? 0 : MathF.Sqrt(2f / Math.Clamp(all, 2, Most));
}
