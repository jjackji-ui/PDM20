namespace PDM10.App.Calc;

// 사용자 요청 : Recipe 화면의 MBR Diameter는 (구) 15/25/50mm 명목 규격을 실측값으로 보정하던 방식을
// 없애고, 입력값을 항상 실제(실측) 지름으로 그대로 쓴다.
public static class MembraneGeometry
{
    public static double AreaM2(double diameterMm)
    {
        double radiusM = diameterMm / 1000.0 / 2.0;
        return Math.PI * radiusM * radiusM;
    }
}
