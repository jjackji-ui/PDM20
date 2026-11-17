using System.IO;

namespace PDM10.App.IO;

public class RecipeBlockData
{
    public int Index { get; set; }
    public int Temperature { get; set; }
    public double Pressure { get; set; }
    public bool IsWet { get; set; }
}

// sw.md "recipe" 전역변수 / "recipe code" 절 (m_arrRcp[,]) 대응
public class RecipeData
{
    public string Name { get; set; } = ""; // 파일명(확장자 제외) = m_sRcpName
    public string CellType { get; set; } = "";
    public double ThicknessUm { get; set; }   // m_arrRcp[0,1]
    public double DiameterMm { get; set; }    // m_arrRcp[0,2]
    // 사용자 요청 : Cell Volume은 Rcp 화면(MBR Diameter 다음 자리)에 있는 값이므로 hwconfig.txt가
    // 아니라 recipe(.rcp)에 저장한다 - recipe마다 다른 값을 가질 수 있다.
    public double CellVolumeDm3 { get; set; } = 0.075;
    public int IntervalSec { get; set; }   // m_arrRcp[0,3]
    public string MaterialType { get; set; } = "";  // m_arrRcp[0,4]
    public string Manufacturer { get; set; } = "";  // m_arrRcp[0,5]
    // 사용자 요청 : Main 화면에서 편집하는 질소 퍼지 목표압력/반복 횟수. process.pcs의 SPT 값/반복
    // 횟수를 대체한다(WorkEngine.RunProcessPcsAsync 참고). 둘 다 양의 정수 - N2 Pressure는 1~4,
    // Fuzz Count는 1~5 범위(AppState.OnKeypadEnter에서 clamp).
    public int N2PressureBar { get; set; } = 4;
    public int PurgeCount { get; set; } = 3;
    public List<RecipeBlockData> Blocks { get; set; } = new();
}

// \ref\recipe.rcp 샘플 포맷 파서/작성기.
// 사용자 요청 : 헤더를 한 줄에 콤마로 몰아쓰지 않고 "라벨,값" 한 줄씩(엑셀에서 열면 A열=라벨,
// B열=값)으로 바꾸고, Rcp 화면에 보이는 순서(Recipe Name -> MBR Thickness -> MBR Diameter ->
// Cell Volume -> Material Name)를 따르게 한 뒤, Rcp 화면에는 없지만 recipe에
// 포함되는 나머지 값(N2 Pressure/Purge Cycle/Interval Time, 전부 Main 화면에서 편집)을 이어 쓴다.
// 그 다음 빈 줄 하나, 그 다음 recipe block들(기존 형식 그대로), 마지막 EOF.
// 새 형식:
//   Recipe Name,이름
//   Cell Type,셀 타입
//   MBR Thickness,두께
//   MBR Diameter,직경
//   Cell Volume,부피(dm³)
//   Material Name,재질
//   Manufacturer,제조사
//   N2 Pressure,질소압력
//   Purge Cycle,퍼지횟수
//   Interval Time,간격초
//   (빈 줄)
//   index,temp,pressure,Dry|Wet  (최대 10개)
//   EOF
// 버그 수정 : 기존(이 형식 도입 전) recipe 파일은 첫 줄이 "0,두께,직경,간격,재질,제조사,질소,퍼지"
// 형태 한 줄이었다(Cell Volume은 그때 hwconfig.txt 소속이라 없었음) - 이미 저장되어 있는 파일들이
// 깨지지 않도록, 첫 줄 첫 칸이 "0"이면 그 옛 형식으로 읽는다(Recipe Name은 어차피 파일명에서
// 얻으므로 새 형식에서도 이 줄은 쓰기만 하고 읽지는 않는다).
public static class RecipeFile
{
    public static RecipeData Load(string path)
    {
        var lines = File.ReadAllLines(path);
        var nonEmpty = lines.Where(l => l.Trim().Length > 0).ToList();
        if (nonEmpty.Count == 0) throw new InvalidDataException($"빈 recipe 파일: {path}");

        var data = new RecipeData { Name = Path.GetFileNameWithoutExtension(path) };

        bool isOldFormat = nonEmpty[0].Split(',')[0].Trim() == "0";
        if (isOldFormat)
        {
            var header = nonEmpty[0].Split(',');
            data.ThicknessUm = double.Parse(header[1]);
            data.DiameterMm = double.Parse(header[2]);
            data.IntervalSec = int.Parse(header[3]);
            data.MaterialType = header.Length > 4 ? header[4] : "";
            data.Manufacturer = header.Length > 5 ? header[5] : "";
            data.N2PressureBar = header.Length > 6 && int.TryParse(header[6], out var n2p) ? n2p : 4;
            data.PurgeCount = header.Length > 7 && int.TryParse(header[7], out var pc) ? pc : 3;

            for (int k = 1; k < nonEmpty.Count; k++)
            {
                if (nonEmpty[k].Equals("EOF", StringComparison.OrdinalIgnoreCase)) break;
                if (nonEmpty[k].Equals("EOR", StringComparison.OrdinalIgnoreCase)) break;
                var f = nonEmpty[k].Split(',');
                data.Blocks.Add(new RecipeBlockData
                {
                    Index = int.Parse(f[0]),
                    Temperature = int.Parse(f[1]),
                    Pressure = double.Parse(f[2]),
                    IsWet = f[3].Trim().Equals("Wet", StringComparison.OrdinalIgnoreCase),
                });
            }
            return data;
        }

        int i = 0;
        for (; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0) { i++; break; }
            var parts = line.Split(',', 2);
            if (parts.Length < 2) continue;
            string value = parts[1].Trim();
            switch (parts[0].Trim())
            {
                case "Cell Type": data.CellType = value; break;
                case "MBR Thickness": data.ThicknessUm = double.Parse(value); break;
                case "MBR Diameter": data.DiameterMm = double.Parse(value); break;
                case "Cell Volume": data.CellVolumeDm3 = double.Parse(value); break;
                case "Material Name":
                case "Material Type": data.MaterialType = value; break;
                case "Manufacturer": data.Manufacturer = value; break;
                case "N2 Pressure": data.N2PressureBar = int.Parse(value); break;
                case "Purge Cycle": data.PurgeCount = int.Parse(value); break;
                case "Interval Time": data.IntervalSec = int.Parse(value); break;
                // "Recipe Name"은 파일명에서 이미 얻으므로 여기서는 읽지 않는다(쓰기 전용).
            }
        }

        for (; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0) continue;
            if (line.Equals("EOF", StringComparison.OrdinalIgnoreCase)) break;
            if (line.Equals("EOR", StringComparison.OrdinalIgnoreCase)) break;
            var f = line.Split(',');
            data.Blocks.Add(new RecipeBlockData
            {
                Index = int.Parse(f[0]),
                Temperature = int.Parse(f[1]),
                Pressure = double.Parse(f[2]),
                IsWet = f[3].Trim().Equals("Wet", StringComparison.OrdinalIgnoreCase),
            });
        }
        return data;
    }

    public static void Save(RecipeData data, string path)
    {
        FilePaths.EnsureFolders();
        var lines = new List<string>
        {
            $"Recipe Name,{data.Name}",
            $"Cell Type,{data.CellType}",
            $"MBR Thickness,{data.ThicknessUm}",
            $"MBR Diameter,{data.DiameterMm}",
            $"Cell Volume,{data.CellVolumeDm3}",
            $"Material Name,{data.MaterialType}",
            $"Manufacturer,{data.Manufacturer}",
            $"N2 Pressure,{data.N2PressureBar}",
            $"Purge Cycle,{data.PurgeCount}",
            $"Interval Time,{data.IntervalSec}",
            "",
        };
        foreach (var b in data.Blocks)
            lines.Add($"{b.Index},{b.Temperature},{b.Pressure},{(b.IsWet ? "Wet" : "Dry")}");
        lines.Add("EOF");
        File.WriteAllLines(path, lines);
    }
}
