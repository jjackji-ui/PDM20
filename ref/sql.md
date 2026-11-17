장비의 sql은 sqlite를 사용하며 향후 다른 장비의 데이터를 모으고 정밀분석을 서버에 실행할 때 PostgreSQL 확장성을 고려하여 설계한다.
sql의 저장과 내용은 '\ref\막의 수소 투과율 측정 장치 및 방법 1020210061340A.pdf' 의 특허내용을 바탕으로 하되, 분리막 분석(크로스오버) 계산 알고리즘은 \ref\crossover.py, \ref\intake.py 파이썬 코드를 1차 기준으로 한다. 특허문서는 이론적 배경 참고용이며, 특허와 파이썬 코드 내용이 다르면 파이썬 코드를 따른다.
기본 틀은 \ref\sqlite_Set.docx을 참고로 하되 이 틀은 위의 특허를 기반으로 만들어졌으며, 개선될 수 있다
sqlite는 \ref\permeus.db을 참고로 하되 위의 특허를 기반으로 만들어졌으며, 개선될 수 있다
측정 결과는 출력.xlsx(구 raw.csv, 3개 시트 구성은 \ref\sw.md 참고)의 sheet1(result)에 \ref\report_1.pdf, \ref\report_2.pdf, \ref\report_3.pdf 샘플과 같은 결과값을 최대한 보여주고, 측정이 끝나면 이와같은 pdf레포트를 만든다.
임시로 만들어진 sql을 바탕으로 아래 장비의 데이터를 연결했으며, 개선될 수 있다.

## 테이블 구조
기존에는 실험 헤더/블록별 조건/계산 결과가 한 목록에 섞여 있었음. 아래와 같이 4개 테이블로 정규화한다.

### TB_EXPERIMENT (실험 헤더, 1 row = recipe.rcp 1개 실행 = 측정 세션 1회)
exp_id			(PK) = serialNo + raw_file name
serial_no		= info.pcs Serial No ; 사용자 요청 - exp_id 접두어를 파싱하지 않고도 측정 장비를 바로 매칭할 수 있도록 별도 컬럼으로도 저장
membrane_name	(막 이름) = str_membName
org_name		= m_sOrgName ;(사용기관)
contact			= m_sContact ; (담당자)
email			= m_sEmail ; email	(이메일)
operator		= m_sOperator ; (측정자)

thickness_um	= m_arrRcp[0,1] ; membrane Thickness; 두께 (µm), 소수점 5자리까지 자유 입력(REAL)
area_m2			= m_arrRcp[0,2](MBR Diameter, mm) 값으로 계산한 막 면적. 사용자 요청으로 (구) 15/25/50mm 3종 규격별 보정(50→44.04mm/25→21.82mm/15→12.29mm)은 폐기됨 - Diameter는 소수점 5자리까지 자유 입력이며, 입력값을 보정 없이 그대로 실측 지름으로 써서 area_m2 = π×(diameter_mm/1000/2)²로 계산한다(ui.md 참고)
interval_s		= m_arrRcp[0,3] ; 로깅 간격 (s)
material_type	= m_arrRcp[0,4] ; Material Name (소재)
manufacturer	= m_arrRcp[0,5] ; Manufacturer (제조사)

volume_dm3		= m_dCV ; Cell Volume 셀 부피 (dm³)
exp_date		= m_sExpDate	;측정일(년월일)
raw_file		= m_sRawFName	;출력.xlsx 파일명(구 raw_file)
recipe_name		= m_sRcpName	;recipe 이름

### TB_RECIPE_BLOCK (recipe 블록별 설정조건, 1 row = m_arrRcp[1~10,] 블록 1개)
block_id			(PK)
exp_id				(FK → TB_EXPERIMENT.exp_id)
block_no			= 1~10 (m_arrRcp 배열 index)
set_temperature_c	= m_arrRcp[n,1] ; Temperaure (설정 온도, ℃)
set_pressure_bar	= m_arrRcp[n,2] ; Cell Pressure 설정압력. 저장/계산 기준 단위는 bar이며, 화면 표기는 필요에 따라 "bar (psi)"로 병기한다(psi 단독 표기는 하지 않음)
condition_type		= m_arrRcp[n,3] ; Dry/Wet (recipe.rcp 원본 텍스트 "Dry"/"Wet" 그대로 저장)

### TB_RESULT (크로스오버 계산 결과, 1 row = 블록 1개의 측정 결과 = 출력.xlsx sheet1 한 행)
crossover.py 반환 키	| DB 컬럼			| 단위			| 설명
result_id			| result_id (PK)		| —			| uuid
exp_id				| exp_id (FK)			| —			| TB_EXPERIMENT 참조
block_no			| block_no (FK)		| —			| TB_RECIPE_BLOCK 참조
flux_umol_m2_s		| flux_umol_m2_s		| µmol·s⁻¹·m⁻²	| 수소 투과 flux
permeance_GPU		| permeance_gpu		| GPU			| 투과도 (막 특성)
permeability_barrer	| permeability_barrer	| barrer		| 투과계수 (소재 고유)
dP_bar				| dp_bar			| bar			| 적용 기준 ΔP
n_points_in_window	| n_points_window		| 개수			| 윈도우 내 점 수
(EOS 라벨)			| eos_model			| —			| Fu-Shui H2 EOS

### TB_RAW_LOG (원시 시계열 데이터, 출력.xlsx sheet2/raw와 1:1 대응)
raw_id			(PK)
exp_id			(FK → TB_EXPERIMENT.exp_id)
block_no		(FK → TB_RECIPE_BLOCK.block_no)
seq_index		= index
log_time		= time (24시분초)
temperature_c	= temperature
pressure_bar	= pressure

### TB_ALARM_LOG (알람/이벤트 이력, \ref\sw.md "알람 처리" 절 참고)
alarm_id		(PK)
exp_id			(FK → TB_EXPERIMENT.exp_id, nullable — 측정 중이 아닐 때 발생한 알람은 NULL)
occurred_at		알람 발생 시각
alarm_type		N2_ERROR / H2_CHECK / TEMP_TIMEOUT / PRESSURE_TIMEOUT / COMM_FAIL / EMG / DOOR_OPEN / PUMP_WATER_CHECK 등
message			사용자에게 표시한 메시지
resolved_at		해소/재개 시각 (nullable)
resolved_by		재개(Resume) 조작을 수행한 operator (nullable, EMG는 수동 리셋 조작자)

### TB_EVENT_LOG (Hst 화면 History/Log 보기용 활동 기록 — TB_ALARM_LOG와 별개, 실험/장비 연결 없이 시간순 기록만 함)
event_id		(PK)
occurred_at		기록 시각 (yyyy-MM-dd HH:mm:ss)
message			짧은 영어 문장 (예: "User started measurement: NR212", "Recipe block 1/4 started: 30C, 9bar, Wet")
