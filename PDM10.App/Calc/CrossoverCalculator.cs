namespace PDM10.App.Calc;

public class CrossoverResult
{
    public double FluxUmolM2S { get; set; }
    public double PermeanceGpu { get; set; }
    public double PermeabilityBarrer { get; set; }
    public double DpBar { get; set; }
    public int NPointsWindow { get; set; }
    public string EosModel { get; } = "Fu-Shui H2 EOS";
}

// \ref\crossover.py 포팅 (Fu-Shui 고압 H2 EOS 기반 Pressure Decay Method).
// agents.md/sql.md 지침: 특허문서보다 이 파이썬 코드를 1차 기준으로 함.
// scipy.brentq -> 이분법(bisection), numpy.polyfit(1차) -> 최소자승 직선회귀로 대체(동일 결과).
public static class CrossoverCalculator
{
    private const double TC = 33.19, PC = 13.13, VC = 0.0641, ZC = 0.30499;
    private const double GpuSi = 3.35e-10; // 1 GPU = 3.35e-10 mol m^-2 s^-1 Pa^-1

    private static double ReducedVolume(double pAbsBar, double tK)
    {
        double Tr = tK / TC;
        double Pr = pAbsBar / PC;
        double F(double vr) =>
            Tr / (ZC * (vr + 0.13636) - 1.0 / 8) -
            (27.0 / 64) / (Math.Sqrt(Tr) * ZC * ZC * Math.Pow(vr + 0.13636, 2)) - Pr;
        return Bisect(F, 0.42, 1e6);
    }

    // crossover.py의 scipy.optimize.brentq(f, a, b) 대체 (같은 브래킷 [a,b], 부호가 반대인 두 끝점 사이에서 근을 찾음)
    private static double Bisect(Func<double, double> f, double a, double b, int maxIter = 200, double tol = 1e-12)
    {
        double fa = f(a), fb = f(b);
        for (int i = 0; i < maxIter; i++)
        {
            double c = (a + b) / 2;
            double fc = f(c);
            if (Math.Abs(fc) < tol || (b - a) / 2 < tol) return c;
            if (Math.Sign(fc) == Math.Sign(fa)) { a = c; fa = fc; }
            else { b = c; fb = fc; }
        }
        return (a + b) / 2;
    }

    private static double Moles(double pAbsBar, double tK, double volumeDm3)
    {
        double vr = ReducedVolume(pAbsBar, tK);
        return volumeDm3 / (vr * VC);
    }

    // numpy.polyfit(x, y, 1)[0] (기울기)와 동일한 최소자승 직선회귀
    private static double LinearSlope(IReadOnlyList<double> x, IReadOnlyList<double> y)
    {
        int n = x.Count;
        double sx = x.Sum(), sy = y.Sum();
        double sxy = 0, sxx = 0;
        for (int i = 0; i < n; i++) { sxy += x[i] * y[i]; sxx += x[i] * x[i]; }
        return (n * sxy - sx * sy) / (n * sxx - sx * sx);
    }

    /// <param name="tSeconds">시간(초), peak(최고압력) 이전 구간 포함 전체 시계열</param>
    /// <param name="pGaugeBar">게이지 압력(bar), tSeconds와 1:1 대응</param>
    public static CrossoverResult Compute(
        IReadOnlyList<double> tSeconds, IReadOnlyList<double> pGaugeBar,
        double areaM2, double volumeDm3, double thicknessUm, double temperatureC,
        double pOffsetBar, double windowLoBar, double windowHiBar)
    {
        double tK = temperatureC + 273.15;

        // 최고압력(peak) 이후 감압 구간만 사용
        int peak = 0;
        for (int i = 1; i < pGaugeBar.Count; i++) if (pGaugeBar[i] > pGaugeBar[peak]) peak = i;
        var pg = pGaugeBar.Skip(peak).ToArray();
        var t = tSeconds.Skip(peak).ToArray();
        var pAbs = pg.Select(p => p + pOffsetBar).ToArray();

        // 양자화된(quantized) 압력 변화 지점의 중간점으로 대표값 축약 (센서 분해능 대응)
        var chg = new List<int>();
        for (int i = 1; i < pg.Length; i++) if (pg[i] != pg[i - 1]) chg.Add(i);
        if (chg.Count < 2)
            throw new InvalidOperationException("기울기를 구하기에 압력 변화 지점이 부족합니다.");

        var mid = new List<int> { (int)Math.Round(chg[0] / 2.0) };
        for (int j = 1; j < chg.Count; j++) mid.Add((int)Math.Round((chg[j] + chg[j - 1]) / 2.0));

        var tm = mid.Select(i => t[i]).ToArray();
        var pgM = mid.Select(i => pg[i]).ToArray();
        var paM = mid.Select(i => pAbs[i]).ToArray();

        var selIdx = Enumerable.Range(0, pgM.Length).Where(i => pgM[i] >= windowLoBar && pgM[i] <= windowHiBar).ToArray();
        if (selIdx.Length < 2)
            throw new InvalidOperationException($"윈도우 [{windowLoBar},{windowHiBar}]bar 내 데이터가 부족합니다.");

        var tSel = selIdx.Select(i => tm[i]).ToArray();
        var nMoles = selIdx.Select(i => Moles(paM[i], tK, volumeDm3)).ToArray();
        double slope = LinearSlope(tSel, nMoles); // mol/s, 감압이므로 음수

        double fluxSi = Math.Abs(slope) / areaM2;                 // mol m^-2 s^-1
        double dPPa = selIdx.Select(i => pgM[i]).Average() * 1e5; // 창 구간 평균 게이지압 -> Pa
        double permeanceSi = fluxSi / dPPa;                       // mol m^-2 s^-1 Pa^-1
        double gpu = permeanceSi / GpuSi;
        double barrer = gpu * thicknessUm;

        return new CrossoverResult
        {
            FluxUmolM2S = fluxSi * 1e6,
            PermeanceGpu = gpu,
            PermeabilityBarrer = barrer,
            DpBar = dPPa / 1e5,
            NPointsWindow = selIdx.Length,
        };
    }
}
