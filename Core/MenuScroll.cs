namespace ConText.Core;

// A wheel never changes selection. Accumulate touchpad deltas to a whole notch.
public sealed class MenuScroll
{
    int remainder;
    public void Reset() => remainder=0;
    public double Offset(double current,double maximum,double viewport,int delta,int lines)
    {
        if (maximum<=0 || lines==0) { Reset(); return current; }
        if (Math.Sign(delta)!=Math.Sign(remainder)) Reset();
        int total = remainder + Math.Clamp(delta,-32768,32767);
        int ticks = Math.DivRem(total,120,out remainder);
        return Math.Clamp(current-ticks*(lines<0?Math.Max(1,viewport):lines),0,maximum);
    }
}
