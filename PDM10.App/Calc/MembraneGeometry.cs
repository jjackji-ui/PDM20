namespace PDM10.App.Calc;

// sql.md area_m2 계산 규칙 : 막 홀더 규격이 15/25/50mm 3종으로 고정됨
public static class MembraneGeometry
{
    public static double AreaM2(int nominalDiameterMm)
    {
        double actualDiameterMm = nominalDiameterMm switch
        {
            50 => 44.04,
            25 => 21.82,
            15 => 12.29,
            _ => nominalDiameterMm, // 미확정 케이스 - sql.md 참고, 실측 전까지 명목값 그대로 사용
        };
        double radiusM = actualDiameterMm / 1000.0 / 2.0;
        return Math.PI * radiusM * radiusM;
    }
}
