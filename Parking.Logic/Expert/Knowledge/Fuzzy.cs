namespace Parking.Logic.Expert.Knowledge;

// Нечёткая логика: истинность высказывания задаётся степенью принадлежности в [0, 1].
public static class Fuzzy
{
    public static double Clamp(double value) => Math.Clamp(value, 0, 1);
    public static double And(params double[] values) => values.Length == 0 ? 1 : values.Min();
    public static double Or(params double[] values) => values.Length == 0 ? 0 : values.Max();
    public static double Not(double value) => 1 - Clamp(value);
    public static double Scale(double value, double strength) => Clamp(value) * Math.Clamp(strength, 0, 1);

    // S-образная (линейная) функция принадлежности: 0 до from, 1 после to.
    public static double Ramp(double value, double from, double to)
    {
        if (to <= from) return value >= to ? 1 : 0;
        return Clamp((value - from) / (to - from));
    }

    // Трапециевидная функция принадлежности [a, b, c, d].
    public static double Trapezoid(double value, double a, double b, double c, double d)
    {
        if (value <= a || value >= d) return 0;
        if (value >= b && value <= c) return 1;
        return value < b ? (value - a) / (b - a) : (d - value) / (d - c);
    }
}
