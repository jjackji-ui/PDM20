using Microsoft.Data.Sqlite;
using PDM10.App.IO;

namespace PDM10.App.Data;

// sql.md "테이블 구조" 절 DDL 그대로 반영 (TB_EXPERIMENT/TB_RECIPE_BLOCK/TB_RESULT/TB_RAW_LOG/TB_ALARM_LOG)
public static class PdmDatabase
{
    public static string ConnectionString => $"Data Source={FilePaths.DatabasePath}";

    public static void EnsureCreated()
    {
        using var conn = new SqliteConnection(ConnectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS TB_EXPERIMENT (
                exp_id         TEXT PRIMARY KEY,
                membrane_name  TEXT,
                org_name       TEXT,
                contact        TEXT,
                email          TEXT,
                operator       TEXT,
                thickness_um   INTEGER,
                area_m2        REAL,
                interval_s     INTEGER,
                material_type  TEXT,
                manufacturer   TEXT,
                volume_dm3     REAL,
                exp_date       TEXT,
                raw_file       TEXT,
                recipe_name    TEXT
            );

            CREATE TABLE IF NOT EXISTS TB_RECIPE_BLOCK (
                block_id           INTEGER PRIMARY KEY AUTOINCREMENT,
                exp_id              TEXT NOT NULL REFERENCES TB_EXPERIMENT(exp_id),
                block_no            INTEGER NOT NULL,
                set_temperature_c   INTEGER,
                set_pressure_bar    REAL,
                condition_type      TEXT
            );

            CREATE TABLE IF NOT EXISTS TB_RESULT (
                result_id           TEXT PRIMARY KEY,
                exp_id               TEXT NOT NULL REFERENCES TB_EXPERIMENT(exp_id),
                block_no             INTEGER NOT NULL,
                flux_umol_m2_s       REAL,
                permeance_gpu        REAL,
                permeability_barrer  REAL,
                dp_bar               REAL,
                n_points_window      INTEGER,
                eos_model            TEXT
            );

            CREATE TABLE IF NOT EXISTS TB_RAW_LOG (
                raw_id          INTEGER PRIMARY KEY AUTOINCREMENT,
                exp_id           TEXT NOT NULL REFERENCES TB_EXPERIMENT(exp_id),
                block_no         INTEGER NOT NULL,
                seq_index        INTEGER,
                log_time         TEXT,
                temperature_c    REAL,
                pressure_bar     REAL,
                w_tank_temp_c    REAL
            );

            CREATE TABLE IF NOT EXISTS TB_ALARM_LOG (
                alarm_id     INTEGER PRIMARY KEY AUTOINCREMENT,
                exp_id        TEXT REFERENCES TB_EXPERIMENT(exp_id),
                occurred_at   TEXT NOT NULL,
                alarm_type    TEXT NOT NULL,
                message       TEXT,
                resolved_at   TEXT,
                resolved_by   TEXT
            );
            """;
        cmd.ExecuteNonQuery();

        // 사용자 요청 : W-Tank(CH2) 실측 온도도 raw 결과와 함께 DB에 저장한다. CREATE TABLE IF NOT EXISTS는
        // 이미 만들어진 기존 pdm10.db에는 새 컬럼을 추가해주지 않으므로, 컬럼이 없을 때만 마이그레이션한다.
        using var checkCmd = conn.CreateCommand();
        checkCmd.CommandText = "PRAGMA table_info(TB_RAW_LOG)";
        using var reader = checkCmd.ExecuteReader();
        bool hasWTankColumn = false;
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), "w_tank_temp_c", StringComparison.OrdinalIgnoreCase)) { hasWTankColumn = true; break; }
        }
        reader.Close();
        if (!hasWTankColumn)
        {
            using var alterCmd = conn.CreateCommand();
            alterCmd.CommandText = "ALTER TABLE TB_RAW_LOG ADD COLUMN w_tank_temp_c REAL";
            alterCmd.ExecuteNonQuery();
        }
    }
}
