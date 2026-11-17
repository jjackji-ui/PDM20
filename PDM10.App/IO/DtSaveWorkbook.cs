using ClosedXML.Excel;

namespace PDM10.App.IO;

public class DtSaveRow
{
    public int No { get; set; }
    public DateTime Time { get; set; }
    public double Temperature { get; set; }
    public double PressureBar { get; set; }
}

// btn_dtSave(userC_DT Cell Pressure 수동 기록) 저장 파일. 사용자 요청으로 Main의 출력.xlsx(OutputWorkbook)와
// 동일하게 sheet1=result, sheet2=raw, sheet3=recipe 순서를 맞춘다. DT도 Recipe 화면(현재 로드된
// CurrentRecipe)의 두께/직경 값을 그대로 적용해 crossover 계산을 시도하고(AppState 참고), 로드된 recipe가
// 없거나 계산에 실패하면 result 시트는 헤더만 남긴다. recipe 시트는 recipe.rcp 블록 목록이 아니라 저장
// 당시 DT 화면의 Tank/Cell Pressure, 펌프량, 온도 설정값을 "label,value" 형태로 기록한다.
public static class DtSaveWorkbook
{
    public static void Save(string path, IReadOnlyList<DtSaveRow> rows,
        double setTankPressure, double setCellPressure, double setPump, int setTemp, ResultRow? result)
    {
        FilePaths.EnsureFolders();
        using var wb = new XLWorkbook();

        // sheet1 : Main과 동일한 헤더(OutputWorkbook 참고). Recipe가 로드되어 계산 가능했으면 1행만 채운다.
        var s1 = wb.AddWorksheet("result");
        string[] resultHeaders = { "index", "flux_umol_m2_s", "permeance_GPU", "permeability_barrer", "dP_bar", "n_points_in_window", "eos_model", "exp_id", "block_no", "result_id" };
        for (int c = 0; c < resultHeaders.Length; c++) s1.Cell(1, c + 1).Value = resultHeaders[c];
        if (result != null)
        {
            s1.Cell(2, 1).Value = 0;
            s1.Cell(2, 2).Value = result.FluxUmolM2S;
            s1.Cell(2, 3).Value = result.PermeanceGpu;
            s1.Cell(2, 4).Value = result.PermeabilityBarrer;
            s1.Cell(2, 5).Value = result.DpBar;
            s1.Cell(2, 6).Value = result.NPointsWindow;
            s1.Cell(2, 7).Value = result.EosModel;
            s1.Cell(2, 8).Value = result.ExpId;
            s1.Cell(2, 9).Value = result.BlockNo;
            s1.Cell(2, 10).Value = result.ResultId;
        }

        var s2 = wb.AddWorksheet("raw");
        s2.Cell(1, 1).Value = "No";
        s2.Cell(1, 2).Value = "Time";
        s2.Cell(1, 3).Value = "Temperature";
        s2.Cell(1, 4).Value = "Pressure";
        for (int r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            s2.Cell(r + 2, 1).Value = row.No;
            // 사용자 요청 : Time 앞에 날짜도 함께 표기한다(OutputWorkbook과 동일).
            s2.Cell(r + 2, 2).Value = row.Time.ToString("yyyy-MM-dd HH:mm:ss");
            s2.Cell(r + 2, 3).Value = row.Temperature;
            // 사용자 요청 : 압력은 소수점 둘째자리까지 저장한다(OutputWorkbook과 동일).
            s2.Cell(r + 2, 4).Value = Math.Round(row.PressureBar, 2);
        }

        var s3 = wb.AddWorksheet("recipe");
        s3.Cell(1, 1).Value = "Set Tank Pressure (bar)";
        s3.Cell(1, 2).Value = setTankPressure;
        s3.Cell(2, 1).Value = "Set Cell Pressure (bar)";
        s3.Cell(2, 2).Value = setCellPressure;
        s3.Cell(3, 1).Value = "Set Pump (ml/M)";
        s3.Cell(3, 2).Value = setPump;
        s3.Cell(4, 1).Value = "Set Temperature (C)";
        s3.Cell(4, 2).Value = setTemp;

        // 사용자 요청 : 저장값 글자 폭에 맞게 셀 폭 자동 맞춤.
        s1.Columns().AdjustToContents();
        s2.Columns().AdjustToContents();
        s3.Columns().AdjustToContents();

        wb.SaveAs(path);
    }
}
