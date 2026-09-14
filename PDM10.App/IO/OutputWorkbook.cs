using ClosedXML.Excel;

namespace PDM10.App.IO;

public class ResultRow
{
    public string ResultId { get; set; } = Guid.NewGuid().ToString();
    public string ExpId { get; set; } = "";
    public int BlockNo { get; set; }
    public double FluxUmolM2S { get; set; }
    public double PermeanceGpu { get; set; }
    public double PermeabilityBarrer { get; set; }
    public double DpBar { get; set; }
    public int NPointsWindow { get; set; }
    public string EosModel { get; set; } = "Fu-Shui H2 EOS";
    // 사용자 요청 : 크로스오버 계산이 실패한 블록도 실험을 중단하지 않고 다음 블록으로 진행하되,
    // 해당 블록의 계산값 자리에는 이 메시지를 남긴다(null이면 정상 계산됨).
    public string? ErrorMessage { get; set; }
}

public class RawLogRow
{
    public int Index { get; set; }
    public DateTime Time { get; set; }
    public double Temperature { get; set; }
    public double WTankTemp { get; set; } // 사용자 요청 : TM2-22CB CH2(W-Tank, 물탱크) 온도 - Cell 온도 다음 열
    public double Pressure { get; set; }
}

// sw.md "출력.xlsx 작업 저장값" 절 : sheet1=result, sheet2=raw, sheet3=recipe.
// recipe 시트는 사용자 요청으로 Rcp 화면 6개 설정값(1~6행, 라벨/값)-공백(7행)-블록 테이블(8행~) 구조.
public static class OutputWorkbook
{
    public static void Save(string path, IReadOnlyList<ResultRow> results, IReadOnlyList<RawLogRow> raw, RecipeData recipe)
    {
        FilePaths.EnsureFolders();
        using var wb = new XLWorkbook();

        // 사용자 요청 : 첫 번째 열에 인덱스(0부터, raw 시트와 동일한 규칙)를 추가.
        // 사용자 요청 : 크로스오버 계산이 실패한 블록은 실험을 중단하지 않고, 계산값 자리에 "Error"와
        // 실패 사유(error_reason 열)를 남긴다.
        var s1 = wb.AddWorksheet("result");
        string[] resultHeaders = { "index", "flux_umol_m2_s", "permeance_GPU", "permeability_barrer", "dP_bar", "n_points_in_window", "eos_model", "exp_id", "block_no", "result_id", "error_reason" };
        for (int c = 0; c < resultHeaders.Length; c++) s1.Cell(1, c + 1).Value = resultHeaders[c];
        for (int r = 0; r < results.Count; r++)
        {
            var row = results[r];
            s1.Cell(r + 2, 1).Value = r;
            if (row.ErrorMessage != null)
            {
                s1.Cell(r + 2, 2).Value = "Error";
                s1.Cell(r + 2, 3).Value = "Error";
                s1.Cell(r + 2, 4).Value = "Error";
                s1.Cell(r + 2, 5).Value = "Error";
                s1.Cell(r + 2, 6).Value = "Error";
            }
            else
            {
                s1.Cell(r + 2, 2).Value = row.FluxUmolM2S;
                s1.Cell(r + 2, 3).Value = row.PermeanceGpu;
                s1.Cell(r + 2, 4).Value = row.PermeabilityBarrer;
                s1.Cell(r + 2, 5).Value = row.DpBar;
                s1.Cell(r + 2, 6).Value = row.NPointsWindow;
            }
            s1.Cell(r + 2, 7).Value = row.EosModel;
            s1.Cell(r + 2, 8).Value = row.ExpId;
            s1.Cell(r + 2, 9).Value = row.BlockNo;
            s1.Cell(r + 2, 10).Value = row.ResultId;
            s1.Cell(r + 2, 11).Value = row.ErrorMessage ?? "";
        }

        // 사용자 요청 : 1열 헤더를 No로 표기(No, Time, Temperature, W-Tank, Pressure).
        // W-Tank(CH2, 새로 연결한 온도 센서) 열을 Cell 온도(Temperature) 다음 열에 추가한다.
        var s2 = wb.AddWorksheet("raw");
        s2.Cell(1, 1).Value = "No";
        s2.Cell(1, 2).Value = "Time";
        s2.Cell(1, 3).Value = "Temperature";
        s2.Cell(1, 4).Value = "W-Tank";
        s2.Cell(1, 5).Value = "Pressure";
        for (int r = 0; r < raw.Count; r++)
        {
            var row = raw[r];
            s2.Cell(r + 2, 1).Value = row.Index;
            s2.Cell(r + 2, 2).Value = row.Time.ToString("HH:mm:ss");
            s2.Cell(r + 2, 3).Value = row.Temperature;
            s2.Cell(r + 2, 4).Value = row.WTankTemp;
            // 사용자 요청 : 압력은 소수점 둘째자리까지 저장한다.
            s2.Cell(r + 2, 5).Value = Math.Round(row.Pressure, 2);
        }

        // sheet3 : 사용자 요청으로 1~6행에 Rcp 화면과 동일한 라벨(Recipe Name~Manufacturer)로 한 값씩,
        // 7행은 공백, 8행부터 블록 테이블(헤더+데이터), 마지막 EOF.
        var s3 = wb.AddWorksheet("recipe");
        s3.Cell(1, 1).Value = "Recipe Name";     s3.Cell(1, 2).Value = recipe.Name;
        s3.Cell(2, 1).Value = "MBR Thickness";   s3.Cell(2, 2).Value = recipe.ThicknessUm;
        s3.Cell(3, 1).Value = "MBR Diameter";    s3.Cell(3, 2).Value = recipe.DiameterMm;
        s3.Cell(4, 1).Value = "Interval Time";   s3.Cell(4, 2).Value = recipe.IntervalSec;
        s3.Cell(5, 1).Value = "Material Type";   s3.Cell(5, 2).Value = recipe.MaterialType;
        s3.Cell(6, 1).Value = "Manufacturer";    s3.Cell(6, 2).Value = recipe.Manufacturer;
        // 7행 공백
        s3.Cell(8, 1).Value = "Index";
        s3.Cell(8, 2).Value = "Temperature";
        s3.Cell(8, 3).Value = "Pressure";
        s3.Cell(8, 4).Value = "Dry/Wet";
        int recipeRow = 9;
        foreach (var b in recipe.Blocks)
        {
            s3.Cell(recipeRow, 1).Value = b.Index;
            s3.Cell(recipeRow, 2).Value = b.Temperature;
            s3.Cell(recipeRow, 3).Value = b.Pressure;
            s3.Cell(recipeRow, 4).Value = b.IsWet ? "Wet" : "Dry";
            recipeRow++;
        }
        s3.Cell(recipeRow, 1).Value = "EOF";

        // 사용자 요청 : 저장값 글자 폭에 맞게 셀 폭 자동 맞춤.
        s1.Columns().AdjustToContents();
        s2.Columns().AdjustToContents();
        s3.Columns().AdjustToContents();

        wb.SaveAs(path);
    }
}
