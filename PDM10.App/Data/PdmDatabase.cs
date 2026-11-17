using Microsoft.Data.Sqlite;
using PDM10.App.IO;

namespace PDM10.App.Data;

// sql.md "테이블 구조" 절 DDL 그대로 반영 (TB_EXPERIMENT/TB_RECIPE_BLOCK/TB_RESULT/TB_RAW_LOG/TB_ALARM_LOG/TB_EVENT_LOG)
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
                serial_no      TEXT,
                membrane_name  TEXT,
                org_name       TEXT,
                contact        TEXT,
                email          TEXT,
                operator       TEXT,
                thickness_um   REAL,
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
                pressure_bar     REAL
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

            CREATE TABLE IF NOT EXISTS TB_EVENT_LOG (
                event_id     INTEGER PRIMARY KEY AUTOINCREMENT,
                occurred_at   TEXT NOT NULL,
                message       TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();

        // 사용자 요청 : 측정 결과와 측정 장비(Serial No)를 매칭할 수 있도록 TB_EXPERIMENT에 serial_no를
        // 추가한다 - 위와 동일한 이유로 기존 DB는 컬럼이 없을 때만 마이그레이션한다.
        using var checkSerialCmd = conn.CreateCommand();
        checkSerialCmd.CommandText = "PRAGMA table_info(TB_EXPERIMENT)";
        using var serialReader = checkSerialCmd.ExecuteReader();
        bool hasSerialNoColumn = false;
        while (serialReader.Read())
        {
            if (string.Equals(serialReader.GetString(1), "serial_no", StringComparison.OrdinalIgnoreCase)) { hasSerialNoColumn = true; break; }
        }
        serialReader.Close();
        if (!hasSerialNoColumn)
        {
            using var alterSerialCmd = conn.CreateCommand();
            alterSerialCmd.CommandText = "ALTER TABLE TB_EXPERIMENT ADD COLUMN serial_no TEXT";
            alterSerialCmd.ExecuteNonQuery();
        }
    }
}
