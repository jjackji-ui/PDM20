namespace PDM10.App.Hardware;

// agents.md/hw.md : DM420PR 분당 유량(ml/m) <-> rpm 구간별 선형보간(piecewise linear).
// 실측 보정점 4개(원점 포함 5점): (0,0) (50,2.5) (100,10) (500,30) (800,50)
public static class PumpRpmConverter
{
    private static readonly (double Rpm, double MlPerMin)[] Points =
    {
        (0, 0), (50, 2.5), (100, 10), (500, 30), (800, 50),
    };

    // m_iDtSetPump(ml/m, 1~50 범위로 clamp) -> 모터에 실제로 걸 rpm
    public static int MlPerMinToRpm(double mlPerMin)
    {
        double clamped = Math.Clamp(mlPerMin, 1, 50);
        for (int i = 1; i < Points.Length; i++)
        {
            var (rpm0, ml0) = Points[i - 1];
            var (rpm1, ml1) = Points[i];
            if (clamped <= ml1 || i == Points.Length - 1)
            {
                double t = (clamped - ml0) / (ml1 - ml0);
                return (int)Math.Round(rpm0 + t * (rpm1 - rpm0));
            }
        }
        return 0;
    }

    // 참고/표시용 역변환 (rpm -> ml/m)
    public static double RpmToMlPerMin(int rpm)
    {
        double clamped = Math.Clamp(rpm, 0, 800);
        for (int i = 1; i < Points.Length; i++)
        {
            var (rpm0, ml0) = Points[i - 1];
            var (rpm1, ml1) = Points[i];
            if (clamped <= rpm1 || i == Points.Length - 1)
            {
                double t = (clamped - rpm0) / (rpm1 - rpm0);
                return ml0 + t * (ml1 - ml0);
            }
        }
        return 0;
    }
}
