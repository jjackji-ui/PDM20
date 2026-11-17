using Microsoft.Data.Sqlite;

namespace PDM10.App.Data;

public class ExperimentRecord
{
    public string ExpId { get; set; } = "";
    // 사용자 요청 : 측정 결과를 어느 장비(Serial No)·소유자(org_name 등)가 만들었는지 매칭할 수 있도록
    // info.pcs의 Serial No를 exp_id 접두어(부정확하게 파싱해야 함)가 아니라 별도 컬럼으로도 저장한다.
    public string SerialNo { get; set; } = "";
    public string MembraneName { get; set; } = "";
    public string OrgName { get; set; } = "";
    public string Contact { get; set; } = "";
    public string Email { get; set; } = "";
    public string Operator { get; set; } = "";
    public double ThicknessUm { get; set; }
    public double AreaM2 { get; set; }
    public int IntervalS { get; set; }
    public string MaterialType { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public double VolumeDm3 { get; set; }
    public string ExpDate { get; set; } = "";
    public string RawFile { get; set; } = "";
    public string RecipeName { get; set; } = "";
}

// TB_EXPERIMENT 접근 계층. exp_id = serialNo + raw_file name(sql.md), 측정 세션 1회 = 1 row.
// Insert는 WorkEngine(RunSimulatedAsync/RunRealAsync)이, ListAll은 userC_Hst(HstViewModel)가 사용한다.
public static class ExperimentRepository
{
    public static void Insert(ExperimentRecord r)
    {
        using var conn = new SqliteConnection(PdmDatabase.ConnectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO TB_EXPERIMENT
                (exp_id, serial_no, membrane_name, org_name, contact, email, operator,
                 thickness_um, area_m2, interval_s, material_type, manufacturer,
                 volume_dm3, exp_date, raw_file, recipe_name)
            VALUES
                ($exp_id, $serial_no, $membrane_name, $org_name, $contact, $email, $operator,
                 $thickness_um, $area_m2, $interval_s, $material_type, $manufacturer,
                 $volume_dm3, $exp_date, $raw_file, $recipe_name)
            """;
        cmd.Parameters.AddWithValue("$exp_id", r.ExpId);
        cmd.Parameters.AddWithValue("$serial_no", r.SerialNo);
        cmd.Parameters.AddWithValue("$membrane_name", r.MembraneName);
        cmd.Parameters.AddWithValue("$org_name", r.OrgName);
        cmd.Parameters.AddWithValue("$contact", r.Contact);
        cmd.Parameters.AddWithValue("$email", r.Email);
        cmd.Parameters.AddWithValue("$operator", r.Operator);
        cmd.Parameters.AddWithValue("$thickness_um", r.ThicknessUm);
        cmd.Parameters.AddWithValue("$area_m2", r.AreaM2);
        cmd.Parameters.AddWithValue("$interval_s", r.IntervalS);
        cmd.Parameters.AddWithValue("$material_type", r.MaterialType);
        cmd.Parameters.AddWithValue("$manufacturer", r.Manufacturer);
        cmd.Parameters.AddWithValue("$volume_dm3", r.VolumeDm3);
        cmd.Parameters.AddWithValue("$exp_date", r.ExpDate);
        cmd.Parameters.AddWithValue("$raw_file", r.RawFile);
        cmd.Parameters.AddWithValue("$recipe_name", r.RecipeName);
        cmd.ExecuteNonQuery();
    }

    // FilePaths.GenerateRawFileName이 xlsx 파일 미존재만으로는 잡지 못하는 케이스(작업이 xlsx 저장 전에
    // 끝나 TB_EXPERIMENT에는 이미 raw_file이 들어간 경우)를 막기 위한 보조 확인.
    public static bool RawFileExists(string rawFile)
    {
        using var conn = new SqliteConnection(PdmDatabase.ConnectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM TB_EXPERIMENT WHERE raw_file = $raw_file LIMIT 1";
        cmd.Parameters.AddWithValue("$raw_file", rawFile);
        using var reader = cmd.ExecuteReader();
        return reader.Read();
    }

    public static List<ExperimentRecord> ListAll()
    {
        var list = new List<ExperimentRecord>();
        using var conn = new SqliteConnection(PdmDatabase.ConnectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        // 버그 수정 : exp_date는 날짜만(yyyy-MM-dd) 담고 있어 같은 날 여러 번 측정하면 순서가 뒤섞였다
        // (사용자 요청 : 최신 파일이 맨 위로) - 삽입 순서 그대로인 rowid DESC로 정렬한다.
        cmd.CommandText = "SELECT exp_id, serial_no, membrane_name, org_name, contact, email, operator, thickness_um, area_m2, interval_s, material_type, manufacturer, volume_dm3, exp_date, raw_file, recipe_name FROM TB_EXPERIMENT ORDER BY rowid DESC";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new ExperimentRecord
            {
                ExpId = reader.GetString(0),
                // 사용자 요청 : 기존(serial_no 컬럼 추가 전) 행은 NULL이므로 빈 문자열로 대체한다.
                SerialNo = reader.IsDBNull(1) ? "" : reader.GetString(1),
                MembraneName = reader.GetString(2),
                OrgName = reader.GetString(3),
                Contact = reader.GetString(4),
                Email = reader.GetString(5),
                Operator = reader.GetString(6),
                ThicknessUm = reader.GetDouble(7),
                AreaM2 = reader.GetDouble(8),
                IntervalS = reader.GetInt32(9),
                MaterialType = reader.GetString(10),
                Manufacturer = reader.GetString(11),
                VolumeDm3 = reader.GetDouble(12),
                ExpDate = reader.GetString(13),
                RawFile = reader.GetString(14),
                RecipeName = reader.GetString(15),
            });
        }
        return list;
    }
}
