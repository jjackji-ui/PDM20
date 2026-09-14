"""PERMEUS intake: read the Excel form + raw files -> ingest into permeus.db.
Fill 'PERMEUS_접수양식.xlsx', put raw files in the raw/ folder, then run:
    python intake.py            (raw files in ./raw)
    python intake.py <raw_dir>  (raw files elsewhere)
Computed flux/permeance/permeability are written back into the Excel.
"""
import sys, os
from openpyxl import load_workbook
from permeus_db import ingest, init_db

XLSX = "PERMEUS_접수양식.xlsx"
RAW_DIR = sys.argv[1] if len(sys.argv) > 1 else "raw"

INT  = {"is_reference","consent_share","csv_skiprows","csv_pcol"}
FLT  = {"temperature_c","thickness_um","area_m2","volume_dm3","pressure_psi",
        "ref_pressure_bar","interval_s"}

def conv(field, v):
    if v in (None, ""): return None
    if field in INT: return int(float(v))
    if field in FLT: return float(v)
    return str(v)

init_db()
wb = load_workbook(XLSX)
ws = wb["접수(Intake)"]
fields = {ws.cell(3, j).value: j for j in range(1, ws.max_column+1) if ws.cell(3, j).value}
out = {k: fields[k] for k in ("flux_umol_m2_s","permeance_gpu","permeability_barrer","status") if k in fields}

ok = err = 0
for r in range(4, ws.max_row+1):
    exp_id = ws.cell(r, fields["exp_id"]).value
    if not exp_id: continue
    row = {f: conv(f, ws.cell(r, j).value) for f, j in fields.items() if f not in out}
    raw = row.pop("raw_file", None)
    if not raw:
        ws.cell(r, out["status"], "raw_file 없음"); err += 1; continue
    path = raw if os.path.isabs(raw) else os.path.join(RAW_DIR, raw)
    if not os.path.exists(path):
        ws.cell(r, out["status"], f"파일 없음: {raw}"); err += 1; continue
    try:
        res = ingest(csv_path=path, **row)
        ws.cell(r, out["flux_umol_m2_s"], round(res["flux_umol_m2_s"], 2))
        ws.cell(r, out["permeance_gpu"], round(res["permeance_GPU"], 3))
        ws.cell(r, out["permeability_barrer"], round(res["permeability_barrer"], 2))
        ws.cell(r, out["status"], "완료")
        ok += 1
        print(f"  {exp_id}: flux={res['flux_umol_m2_s']:.2f}, {res['permeability_barrer']:.2f} barrer")
    except Exception as e:
        ws.cell(r, out["status"], f"오류: {e}"); err += 1
        print(f"  {exp_id}: ERROR {e}")

wb.save(XLSX)
print(f"\n접수 완료: {ok}건 처리, {err}건 보류.  -> permeus.db 및 {XLSX} 갱신")
