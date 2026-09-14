using Microsoft.Data.Sqlite;
using PDM10.App.IO;

namespace PDM10.App.Data;

public record RecipeBlockRecord(int BlockNo, int TempC, double PressureBar, bool IsWet);
public record RawLogRecord(int BlockNo, int SeqIndex, double TempC, double PressureBar);

// TB_RECIPE_BLOCK / TB_RESULT / TB_RAW_LOG / TB_ALARM_LOG 저장·조회. WorkEngine(저장) + userC_Hst(조회) 공용.
public static class MeasurementRepository
{
    public static void InsertRecipeBlock(string expId, int blockNo, int tempC, double pressureBar, bool isWet)
    {
        using var conn = new SqliteConnection(PdmDatabase.ConnectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO TB_RECIPE_BLOCK (exp_id, block_no, set_temperature_c, set_pressure_bar, condition_type) VALUES ($e,$b,$t,$p,$c)";
        cmd.Parameters.AddWithValue("$e", expId);
        cmd.Parameters.AddWithValue("$b", blockNo);
        cmd.Parameters.AddWithValue("$t", tempC);
        cmd.Parameters.AddWithValue("$p", pressureBar);
        cmd.Parameters.AddWithValue("$c", isWet ? "Wet" : "Dry");
        cmd.ExecuteNonQuery();
    }

    public static void InsertResult(string expId, int blockNo, ResultRow r)
    {
        using var conn = new SqliteConnection(PdmDatabase.ConnectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO TB_RESULT (result_id, exp_id, block_no, flux_umol_m2_s, permeance_gpu, permeability_barrer, dp_bar, n_points_window, eos_model)
            VALUES ($id,$e,$b,$flux,$perm,$barrer,$dp,$n,$eos)
            """;
        cmd.Parameters.AddWithValue("$id", r.ResultId);
        cmd.Parameters.AddWithValue("$e", expId);
        cmd.Parameters.AddWithValue("$b", blockNo);
        // 사용자 요청 : 측정값은 DB에 소수점 둘째자리까지 저장한다.
        cmd.Parameters.AddWithValue("$flux", Math.Round(r.FluxUmolM2S, 2));
        cmd.Parameters.AddWithValue("$perm", Math.Round(r.PermeanceGpu, 2));
        cmd.Parameters.AddWithValue("$barrer", Math.Round(r.PermeabilityBarrer, 2));
        cmd.Parameters.AddWithValue("$dp", Math.Round(r.DpBar, 2));
        cmd.Parameters.AddWithValue("$n", r.NPointsWindow);
        cmd.Parameters.AddWithValue("$eos", r.EosModel);
        cmd.ExecuteNonQuery();
    }

    public static void InsertRawLogBatch(string expId, int blockNo, IReadOnlyList<RawLogRow> rows)
    {
        using var conn = new SqliteConnection(PdmDatabase.ConnectionString);
        conn.Open();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        // 사용자 요청 : W-Tank(CH2) 실측 온도도 raw 결과와 함께 저장한다.
        cmd.CommandText = "INSERT INTO TB_RAW_LOG (exp_id, block_no, seq_index, log_time, temperature_c, pressure_bar, w_tank_temp_c) VALUES ($e,$b,$i,$t,$temp,$p,$wtank)";
        var pE = cmd.Parameters.Add("$e", SqliteType.Text);
        var pB = cmd.Parameters.Add("$b", SqliteType.Integer);
        var pI = cmd.Parameters.Add("$i", SqliteType.Integer);
        var pT = cmd.Parameters.Add("$t", SqliteType.Text);
        var pTemp = cmd.Parameters.Add("$temp", SqliteType.Real);
        var pP = cmd.Parameters.Add("$p", SqliteType.Real);
        var pWTank = cmd.Parameters.Add("$wtank", SqliteType.Real);
        foreach (var row in rows)
        {
            pE.Value = expId; pB.Value = blockNo; pI.Value = row.Index;
            pT.Value = row.Time.ToString("HH:mm:ss"); pTemp.Value = Math.Round(row.Temperature, 2);
            pP.Value = Math.Round(row.Pressure, 2); // 사용자 요청 : 압력은 DB에 소수점 둘째자리까지 저장한다.
            pWTank.Value = Math.Round(row.WTankTemp, 2);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public static List<RecipeBlockRecord> GetRecipeBlocks(string expId)
    {
        var list = new List<RecipeBlockRecord>();
        using var conn = new SqliteConnection(PdmDatabase.ConnectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT block_no, set_temperature_c, set_pressure_bar, condition_type FROM TB_RECIPE_BLOCK WHERE exp_id=$e ORDER BY block_no";
        cmd.Parameters.AddWithValue("$e", expId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(new RecipeBlockRecord(reader.GetInt32(0), reader.GetInt32(1), reader.GetDouble(2), reader.GetString(3) == "Wet"));
        return list;
    }

    public static List<ResultRow> GetResults(string expId)
    {
        var list = new List<ResultRow>();
        using var conn = new SqliteConnection(PdmDatabase.ConnectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT result_id, block_no, flux_umol_m2_s, permeance_gpu, permeability_barrer, dp_bar, n_points_window, eos_model
            FROM TB_RESULT WHERE exp_id=$e ORDER BY block_no
            """;
        cmd.Parameters.AddWithValue("$e", expId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new ResultRow
            {
                ResultId = reader.GetString(0),
                ExpId = expId,
                BlockNo = reader.GetInt32(1),
                FluxUmolM2S = reader.GetDouble(2),
                PermeanceGpu = reader.GetDouble(3),
                PermeabilityBarrer = reader.GetDouble(4),
                DpBar = reader.GetDouble(5),
                NPointsWindow = reader.GetInt32(6),
                EosModel = reader.GetString(7),
            });
        }
        return list;
    }

    public static List<RawLogRecord> GetRawLog(string expId)
    {
        var list = new List<RawLogRecord>();
        using var conn = new SqliteConnection(PdmDatabase.ConnectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT block_no, seq_index, temperature_c, pressure_bar FROM TB_RAW_LOG WHERE exp_id=$e ORDER BY block_no, seq_index";
        cmd.Parameters.AddWithValue("$e", expId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(new RawLogRecord(reader.GetInt32(0), reader.GetInt32(1), reader.GetDouble(2), reader.GetDouble(3)));
        return list;
    }

    // 사용자 요청 : 작업 중 예상치 못한 오류로 xlsx/pdf 저장 단계까지 가지 못해도, DB(TB_RAW_LOG)에
    // 남은 데이터로 raw 시트를 복구할 수 있도록 OutputWorkbook.RawLogRow 형태로 바로 반환한다.
    // W-Tank(CH2)는 이 테이블에 저장되지 않는 값이라 복구 불가 - 0으로 채운다.
    public static List<RawLogRow> GetRawLogRows(string expId)
    {
        var list = new List<RawLogRow>();
        using var conn = new SqliteConnection(PdmDatabase.ConnectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        // 사용자 요청 : W-Tank(CH2) 실측 온도도 함께 복구한다 - 이 컬럼이 생기기 전에 저장된 기존 행은
        // NULL이므로 0으로 대체한다(그 시절 실험은 CH2 자체가 기록되지 않았으니 복구 불가).
        cmd.CommandText = "SELECT seq_index, log_time, temperature_c, pressure_bar, w_tank_temp_c FROM TB_RAW_LOG WHERE exp_id=$e ORDER BY block_no, seq_index";
        cmd.Parameters.AddWithValue("$e", expId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var time = TimeSpan.TryParse(reader.GetString(1), out var t) ? DateTime.Today.Add(t) : DateTime.Now;
            list.Add(new RawLogRow
            {
                Index = reader.GetInt32(0),
                Time = time,
                Temperature = reader.GetDouble(2),
                Pressure = reader.GetDouble(3),
                WTankTemp = reader.IsDBNull(4) ? 0.0 : reader.GetDouble(4),
            });
        }
        return list;
    }

    public static void InsertAlarm(string? expId, string alarmType, string message)
    {
        using var conn = new SqliteConnection(PdmDatabase.ConnectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO TB_ALARM_LOG (exp_id, occurred_at, alarm_type, message) VALUES ($e,$t,$type,$msg)";
        cmd.Parameters.AddWithValue("$e", (object?)expId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$t", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        cmd.Parameters.AddWithValue("$type", alarmType);
        cmd.Parameters.AddWithValue("$msg", message);
        cmd.ExecuteNonQuery();
    }
}
