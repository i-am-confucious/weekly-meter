namespace WeeklyMeter;

// A sample can include many concurrent starts or finishes. Group a large
// change into at most five contacts so the whole gesture fits between polls.
internal sealed class BadgeMotion(int from, int to)
{
    internal const double MergeAt = .76, SplitAt = .49;
    internal const double FloatTime = .63, PopTime = .25;
    private const double Settle = .42;
    private double Stagger => Math.Min(.255, .60 / Math.Max(1, Drops - 1));
    internal bool Rising => to > from;
    internal int Drops => Math.Min(5, Math.Abs(to - from));
    internal double Duration => (Rising ? MergeAt + Settle : SplitAt + FloatTime + PopTime) +
        Math.Max(0, Drops - 1) * Stagger;
    internal double LocalTime(int index, double seconds) => seconds - index * Stagger;
    internal double Contact(int index) => (Rising ? MergeAt : SplitAt) + index * Stagger;
    internal double SplitCue(int index) => Contact(index) - .34;

    internal int CountAt(double seconds)
    {
        int hits = 0;
        while (hits < Drops && seconds >= Contact(hits)) hits++;
        return Drops == 0 ? to : from + (int)((long)(to - from) * hits / Drops);
    }

    internal double ScaleAt(double seconds)
    {
        double scale = 1;
        for (int i = 0; i < Drops; i++)
        {
            double t = seconds - Contact(i);
            if (t < -.19 || t >= Settle) continue;
            if (t < 0)
                scale += (Rising ? -.06 : .075) * Smooth(1 + t / .19);
            else
            {
                // Pull tight, spring past the resting radius, then settle.
                double decay = (1 - Smooth(t / Settle)) * Math.Exp(-4 * t);
                scale += (Rising ? 1 : -1) * decay * (.18 * Math.Sin(20 * t)
                    - (Rising ? .06 : .075) * Math.Cos(20 * t));
            }
        }
        return scale;
    }

    internal static double Smooth(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }
}
