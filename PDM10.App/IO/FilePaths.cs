using System.IO;

namespace PDM10.App.IO;

// 사용자 요청 : 실행 파일 위치와 무관하게 D 드라이브 고정 경로에 저장한다 -
// 출력(xlsx/pdf)은 D:\Result, recipe(*.rcp)는 D:\Recipe, 나머지(DB/설정/pcs 파일)는 D:\System.
public static class FilePaths
{
    public static string RootDir => @"D:\System";
    public static string OutputDir => @"D:\Result";
    public static string RecipeDir => @"D:\Recipe";

    public static string InfoPcsPath => Path.Combine(RootDir, "info.pcs");
    public static string ProcessPcsPath => Path.Combine(RootDir, "process.pcs");
    public static string ReadyPcsPath => Path.Combine(RootDir, "ready.pcs");
    public static string DatabasePath => Path.Combine(RootDir, "pdm10.db");
    public static string HwConfigPath => Path.Combine(RootDir, "hwconfig.txt");
    public static string PidZonesPath => Path.Combine(RootDir, "pidzones.txt");

    public static string OutputXlsxPath(string rawFileName) => Path.Combine(OutputDir, rawFileName + ".xlsx");
    public static string OutputPdfPath(string rawFileName) => Path.Combine(OutputDir, rawFileName + ".pdf");
    public static string RecipePath(string recipeName) => Path.Combine(RecipeDir, recipeName + ".rcp");

    public static void EnsureFolders()
    {
        Directory.CreateDirectory(RootDir);
        Directory.CreateDirectory(OutputDir);
        Directory.CreateDirectory(RecipeDir);
    }

    // sw.md m_sRawFName : 년월일(yymmdd) + 알파벳 소문자(a~z, 중복 시 다음 글자) + recipe name
    // simulate=true면 sw.md "시뮬레이션 결과 파일명" 규칙에 따라 끝에 "_S"를 붙인다.
    // isTaken : xlsx 파일 존재 여부만으로는 부족하다 - 작업이 xlsx 저장 전(취소/알람/오류)에 끝나면
    // TB_EXPERIMENT에는 이미 exp_id가 들어갔는데 xlsx는 없는 상태가 되어, 다음 Start에서 같은 글자를
    // 다시 골라 INSERT가 UNIQUE constraint(exp_id)로 실패한다. 호출측에서 DB 중복 여부도 넘겨받아 같이 확인한다.
    public static string GenerateRawFileName(string recipeName, bool simulate, Func<string, bool>? isTaken = null)
    {
        EnsureFolders();
        string datePart = DateTime.Now.ToString("yyMMdd");
        string suffix = simulate ? "_S" : "";
        for (char c = 'a'; c <= 'z'; c++)
        {
            string candidate = $"{datePart}{c}_{recipeName}{suffix}";
            if (File.Exists(OutputXlsxPath(candidate))) continue;
            if (isTaken != null && isTaken(candidate)) continue;
            return candidate;
        }
        throw new InvalidOperationException("오늘자 파일명 접미사(a~z)를 모두 사용했습니다.");
    }
}
