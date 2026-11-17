namespace PDM10.App.Calc;

public static class PressureTolerance
{
    public const double DefaultBar = 0.3;
    public const double MinimumBar = 0.1;
    public const double MaximumBar = 0.5;

    public static double Normalize(double value) =>
        double.IsFinite(value)
            ? Math.Clamp(Math.Round(value, 1), MinimumBar, MaximumBar)
            : DefaultBar;

    public static (double LowBar, double HighBar) WindowAround(double targetBar, double toleranceBar)
    {
        double tolerance = Normalize(toleranceBar);
        return (Math.Max(0, targetBar - tolerance), targetBar + tolerance);
    }
}
