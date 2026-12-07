namespace Phone;

public static class SliderGestureMath
{
    public const double DpPerNotch = 10.0;
    public static int RelativeNotches(double startX, double currentX) => (int)Math.Truncate((currentX - startX) / DpPerNotch);
    public static byte AbsoluteValue(double x, double width) => width <= 0 ? (byte)0 : (byte)Math.Clamp(Math.Round(x * 255 / width), 0, 255);
    public static IEnumerable<sbyte> SplitDelta(int delta) { while (delta != 0) { int p = Math.Clamp(delta, -127, 127); yield return (sbyte)p; delta -= p; } }
}
