#sw.md

##Loading
장비 시작시 \ref\info.pcs, \ref\process.pcs, \ref\recipe.rcp 값을 읽어 데이터를 입력하고 ui.md의 각 화면에 표시하며, 파일이 없다면 형식에 맞게 초기 생성한다.
info.pcs의 마지막 작업한 recipe(m_sRcpName)를 우선 로드하고, 파일이 없거나 로드에 실패하면 디폴트 recipe를 자동
생성해 시작한다: 이름 "Default", Thickness 2um, Diameter 50mm, Interval 20s, 블록 4개 —
30℃/9bar/Dry, 60℃/9bar/Dry, 30℃/9bar/Wet, 60℃/9bar/Wet.
메인 레시피 요약의 Pressure Tolerance는 기본 ±0.3bar이며 ±0.1~±0.5bar 중 선택한다. 값은 info.pcs에 즉시 저장되고 다음 실행 시 복원된다. Work 측정 정지점, crossover 계산 윈도우, Tank 충전 목표 및 PDF 그래프 윈도우에 같은 허용범위를 적용한다. 출력.xlsx의 recipe 시트에도 측정 당시 설정값을 기록한다.
ARIO C-MT 네트워크 통신을 열어 digital과 analog를 연결한다.
RS-485 통신을 열어 펌프 모터 드라이버와 온도 컨트롤러를 연결한다.
\ref\ready.pcs를 실행해 장비 준비상태를 점검한다. N2 가스를 열어 있는지 확인, 수소 가스를 열어 있는지 확인
N2 on, tank p check ? N2 error, (수소는 신터디스크 있어 확인 안cell p check ok, h2 check), temp check, emg, door check, pump water check

##Ending
장비 종료시 \ref\info.pcs에 기존 정보와 마지막 작업한 m_sRawFName, m_sRcpName을 업데이트 한다.
DO는 '0'으로 온도 끄고, 펌프 끈다.

##Emergency
m_bDI01 = 1로 바뀌면 비상스위치가 눌린것으로 비상 정지한다.
m_iLED=3;
온도, 히터 off, 펌프 off ("일시정지/비상정지 공통 안전동작" 절 참고)
DO 1~5까지 off 해서 valve 가스 공급(NC)은 닫고 vent(NO)는 연다
PC 내장 스피커로 경고음(beep) 재생 (하드웨어 부저용 DO 없음, io.md 참고)
m_bDI01이 0으로 복귀해도 자동으로 Ready 상태로 돌아가지 않으며, 운영자가 수동으로 확인/리셋해야 복귀한다.

## 일시정지 / 비상정지 공통 안전동작
아래 상황 모두에서 공통으로 수행하는 안전동작이다: (1)레시피 실행 중 알람 발생, (2)통신 3회 재시도 실패 후 3분 타임아웃으로 인한 단절 알람, (3)비상정지(EMG), (4)btn_Stop에 의한 작업 중단.
1. temp_Stop() 호출 — 온도 제어 정지(히터 off)
2. mot_Stop() 호출 — 펌프 정지
3. m_iLED를 상황에 맞게 전환(알람/일시정지=2 orange, 비상정지=3 red)
4. 발생 원인과 시각을 DB 알람 로그에 기록

## 알람 처리
Loading/Work Start 중 아래 조건 발생시 알람으로 처리한다: N2 error, H2 check 실패, 온도/압력 도달 타임아웃(60분 초과), 통신 단절(hw.md CommPolicy 참고), Emg, Door open, Pump water check 실패.
- 알람 종류별 안내 메시지를 팝업으로 표시한다.
- 레시피 실행 중 알람 발생시 즉시 일시정지 처리하고 m_iLED=2(orange)로 전환한다(진행 중이던 블록 상태는 유지).
- 일시정지 시 공통 안전동작은 위 "일시정지/비상정지 공통 안전동작" 절을 따른다.
- 알람 발생/해제 이력은 DB 알람 로그 테이블에 저장한다(sql.md 참고).
- 원인이 해소되면 운영자가 확인 후 재개(Resume) 또는 중단(Stop)을 선택한다.

##전역변수 
; SW
m_sSerialNo ; 장비 Serial No
m_iLED ; 0:ready, 1:working, 2:warring, 3:emergency ; m_bDO06,7,8을 통해 색을 만들고 0-blue, 1-green, 2-orange, 3-red

; IO Hardware
m_bDO01(sol N2 on=1, off=0) : DO 01
m_bDO02(sol H2 on=1, off=0) : DO 02
m_bDO03(sol Cell on=1, off=0) : DO 03
m_bDO04(sol Vent on=1, off=0) : DO 04
m_bDO05(Fan on=1, off=0) : DO 05 (냉각용. 온도컨트롤러 CH1 RUN/히터 상태에 연동하지 않으며, 수동 제어 및 WorkEngine 냉각 구간에서만 ON)
m_bDO06(LED R on=1, off=0) : DO 06
m_bDO07(LED G on=1, off=0) : DO 07
m_bDO08(LED B on=1, off=0) : DO 08
m_bDI01(Emg on=1, off=0) : DI 01
m_bDI02(Door on=1, off=0) : DI 02
m_bDI03(Pump water check on=1, off=0) : DI 03
m_dAI01(Pressure Tank, 아날로그 입력) : AI 01
m_dAI02(Pressure Cell, 아날로그 입력) : AI 02
m_dTankP = m_ai01값을 압력값으로 환산(압력 센서 4~20mA=0~10bar 선형 환산, 소수 두째자리, hw.md AI02C2 참고)
m_dCellP = m_ai02값을 압력값으로 환산(압력 센서 4~20mA=0~10bar 선형 환산, 소수 두째자리, hw.md AI02C2 참고)

; RS-485 - Temperature, Water Pump (TM2-22CB는 CH1만 사용, CH2 예비)
m_iPresTemp ; 현재 온도 (TM2-22CB CH1 PV, FC04로 읽음)
m_iDtSetTemp ; 온도 설정값(SV) — Recipe 자동실행과 userC_DT 수동조작이 공용으로 쓰는 단일 작업 SV. temp_Run(), temp_Stop() 명령으로 On/Off. min=25, max=85 범위 강제. recipe 실행 중 도달판정은 CH1(Cell) 목표온도 ±1℃, 타임아웃 없음("공정 기본값" 절 참고).
m_iDtSetPump ; 펌프 유량 설정값(ml/m) — Recipe 자동실행과 userC_DT 수동조작이 공용으로 쓰는 단일 작업 SV. mot_On(), mot_Stop() 명령으로 On/Off. min=1ml/m, max=50ml/m 범위 강제. RPM 환산은 hw.md의 구간별 선형보간표를 따르며, 기존 보정 범위의 상한은 800rpm(50ml/m)이다. 28ml/min 이상 탈조 보고가 있어 고속 유량 시험은 운전 조건을 확인하며 단계적으로 검증한다.
m_bMotDir ; 펌프 방향. false=CCW(Dry), true=CW(Wet) — recipe.rcp Dry/Wet 컬럼 값으로 결정

; recipe
m_sRcpName ; Recipe Name
m_sCellType ; Cell Type — recipe.rcp에 저장하며 앱 종료 후 다음 실행 때 복원
m_dCV ; Cell Volume
m_arrRcp[,] ; recipe 파일 저장, m_arrRcp[0,] 첫 배열을 recipe 헤더 정보가 있고, 다음 1~10까지 각각 배열을 recipe block이라고 명칭, 최대 10개 블럭 생성
	m_arrRcp[0,1] ; membrane Thickness
	m_arrRcp[0,2] ; membrane Diameter — 15/25/50mm 중 택1 고정값(자유입력 아님, sql.md area_m2 계산 참고)
	m_arrRcp[0,3] ; Interval Time
	m_arrRcp[0,4] ; Material Name (recipe.rcp의 "Material Name" 항목)
	m_arrRcp[0,5] ; Manufacturer
	m_arrRcp[1~10,1] ; Temperaure
	m_arrRcp[1~10,2] ; Cell Pressure
	m_arrRcp[1~10,3] ; Dry/Wet — recipe.rcp 원본 텍스트("Dry"/"Wet") 그대로 저장, 실행시 m_bMotDir로 변환
	m_arrRcp[0,] ; Recipe 헤더 정보
	m_arrRcp[1,]~ ; Recipe Block m_arrRcp[2,] 등 한단계씩 블럭으로 Recipe를 저장, 한 블럭 측정이 끝나면 다음 블럭 측정

; sql
m_sExpDate ;측정일(년월일)
m_sRawFName ;년월일(yymmdd) + 알파벳 소문자(a~z: a부터 시작해서 동일한 파일이 존재하면 b, c 순으로 파일명 생성) + recipe name (시뮬레이션 실행이면 끝에 "_S"를 추가로 붙임, "시뮬레이션 모드" 절 참고)
m_sOrgName ;(사용기관)
m_sContact ; (담당자)
m_sEmail ; email	(이메일)
m_sOperator ; (측정자)

## 파일 저장 경로
- 출력.xlsx : {프로그램 실행 폴더}\Output\{m_sRawFName}.xlsx
- recipe 파일들(*.rcp) : {프로그램 실행 폴더}\Recipe\{recipe 파일명}.rcp
- 그 외 파일(info.pcs, process.pcs, ready.pcs, DB, PDF 리포트, hwconfig.txt 등) : 프로그램 실행 폴더(루트)

## userC_DT 하드웨어 설정 팝업
ui.pdf의 P&ID 배치는 그대로 두고, 좌상단의 작은 설정(톱니바퀴) 아이콘을 눌렀을 때만 모달 팝업으로 아래 값을 편집한다(값은 hwconfig.txt에 저장, 앱 시작 시 로드).
- ARIO IP / ARIO Port / RS-485 COM 포트(감지된 포트 목록을 탭으로 순환 선택) / Cell Volume(dm³, m_dCV)
- 온도·펌프 숫자 키패드와 동일한 팝업(숫자+소수점)을 재사용하며, COM 포트만 문자 입력 없이 순환 선택 방식으로 처리한다.
- 저장 후 닫기를 눌러야 hwconfig.txt에 반영되며, ARIO/RS-485 연결은 다음 연결 시도(재시작 또는 재연결) 시점부터 새 값을 사용한다.
- 펌프 Dry/Wet 수동선택(btn_dtPumpWet)도 이 화면에 함께 추가: recipe 없이 userC_DT에서 펌프를 단독 조작할 때 m_bMotDir(CCW=Dry/CW=Wet)을 결정한다. Work Start 실행 중에는 recipe.rcp의 블록별 Dry/Wet 값이 우선한다.

## 출력.xlsx 작업 저장값 (구 raw.csv)
파일 저장시 이름은 m_sRawFName에서 가져와서 \Output\m_sRawFName.xlsx로 저장된다.
- process.pcs(예비동작)와 recipe.rcp(측정 시퀀스) 값을 받아 작업을 수행하고 그 결과값을 저장
- CSV는 시트 구분이 불가능하므로 xlsx(엑셀) 포맷으로 저장하며 3개 시트로 구성: result(측정결과)-sheet1, raw(index, time, temperature, pressure)-sheet2, recipe-sheet3
	- sheet1: sheet name = result ;(측정결과)
	: crossover.py 반환 키	| DB result 컬럼 			| 단위			| 설명 		; sheet 메뉴
	: flux_umol_m2_s 		| result.flux_umol_m2_s		| µmol·s⁻¹·m⁻² 	| 수소 투과 flux
	: permeance_GPU	| result.permeance_gpu		| GPU 		| 투과도 (막 특성)
	: permeability_barrer	| result.permeability_barrer	| barrer 		| 투과계수 (소재 고유)
	: dP_bar 			| result.dp_bar			| bar 			| 적용 기준 ΔP
	: n_points_in_window	| result.n_points_window 	| 개수 		| 윈도우 내 점 수
	: (EOS 라벨)		| result.eos_model 		| — 			| Fu-Shui H2 EOS
	: (uuid) / exp_id 		| result.result_id / exp_id 	| — 			| PK / FK
	- sheet2: sheet name = raw 
	; recipe block 시작하는 정보 첫줄에 입력, ex) m_arrRcp[1~10, ]
	: index, time(24시분초), temperature, pressure을 m_arrRcp[0,3](Interval Time) 간격으로 저장
	; m_arrRcp[1~10, ] recipe block의 각각 작업은 m_dCellP의 값이 '0'이 될때가지 m_arrRcp[0,3](Interval Time) 마다 측정
	; 작업을 다 마치거나 recipe 파일 문서의 EOF를 만나면 측정 종료
	- sheet3: sheet name = recipe
	: recipe.rcp 파일 그대로 저장
	: EOF 다음 한 행을 띄우고 info.pcs의 Serial No/org_name/contact/email/operator/Pressure Tolerance를 1열=제목/2열=내용으로 추가 저장(결과 파일에 장비·소유자 정보와 측정 설정을 매칭). TB_EXPERIMENT.serial_no 컬럼에도 함께 저장한다.

## recipe code
- \ref\recipe.rcp 샘플코드 참고
- 파일은 읽어서 m_arrRcp[,]에 저장
- 첫줄 헤더라인; index, membrane Thickness, membrane Diameter, Interval Time
- 두번째 줄부터 recipe고 최대 10개까지 입력 가능; index, Set Temperature, Cell Pressure, Dry/Wet
- EOF ; recipe 파일의 끝을 나타냄
- EOR : recipe의 끝을 나타내고 다음 recipe가 있음

## 공정 기본값
- 온도 도달 판정: CH1(Cell) 목표온도 ±1℃(절대값), 타임아웃 없음(도달할 때까지 대기)
- 별도의 열평형 대기 없이 CH1(Cell) 온도 도달 후 다음 공정으로 진행한다.
- 압력 도달 판정 허용오차: ±5%
- 도달 판정 타임아웃: 60분 (초과시 알람 처리, "알람 처리" 절 참고) — 온도 대기에는 적용 안 함
- 통신 재시도 3회, 타임아웃 3분 (hw.md CommPolicy 참고)

## Work Start
btn_Start 버튼을 누르면 아래 순서로 작업을 시작하고, recipe가 없으면 'Recipe를 만들거나 불러오세요' 메시지 박스를 띄운다.
recipe가 있으면 하드웨어(ARIO/RS-485) 연결 상태를 확인한다. 연결되어 있지 않으면 '하드웨어 연결이 안됐습니다. 시뮬레이션 하시겠습니까?' 메시지 박스(예/아니오)를 띄우고, '아니오'면 작업을 시작하지 않는다. '예'를 누르면 "시뮬레이션 모드" 절에 따라 가상 데이터로 작업을 수행한다.
1) \ref\process.pcs를 실행해 recipe.rcp 수행을 위한 예비동작(질소 퍼징 등)을 완료하고 작업 준비상태로 만든다.
2) 준비상태가 되면 recipe.rcp(m_arrRcp[1,]~)를 블록 순서대로 실행한다.
	m_arrRcp[1,1] ; 설정 온도값을 셋팅한다. Temperaure. 도달판정은 CH1(Cell) 목표온도 ±1℃, 타임아웃 없음.
	m_arrRcp[1,2] ; Cell Pressure 설정값. 도달판정 허용오차 ±5%, 타임아웃 60분 적용.
	m_arrRcp[1,3] ; recipe.rcp 원본 텍스트("Dry"/"Wet")를 그대로 읽어 m_bMotDir에 저장 — Dry면 펌프를 가동하지 않고, Wet이면 CW로 정해진 유량(ml/m)만큼 가동한다.
	설정 압력까지 도달하면 셀 압력(m_dCellP)이 '0'이 될 때 까지 측정하고, 측정값은 sql db에 저장하고, ui에 그래프와 숫자로 표시한다. crossover.py 계산 윈도우(window_gauge_bar)는 고정값이 아니라 해당 블록 Cell Pressure 설정값(m_arrRcp[n,2]) 기준으로 동적 산출한다(SV±10% — recipe.rcp 샘플 SV=5bar일 때 윈도우(4.5~5.5)bar 비율과 동일하게 일반화).
	recipe block 의 측정이 끝나면 m_arrRcp[2,]단계가 있다면 측정하고, EOF나 더이상 없다면 작업을 종료하고 결과를 출력.xlsx로 저장한다("출력.xlsx 작업 저장값" 절 참고).

작업 중 알람 발생시 처리는 "알람 처리" 절을 따른다.

## 시뮬레이션 모드
하드웨어 미연결 상태에서 btn_start를 눌러 '예'를 선택하면 실제 통신 없이 recipe.rcp 로직 그대로 가상 데이터를 생성해 Work Start와 동일한 흐름(예비동작 → 블록별 온도/압력 도달 → 압력 decay 측정 → crossover 계산 → 저장)을 수행한다.
- 온도/압력 도달 등 시간이 오래 걸리는 구간은 실시간으로 기다리지 않고 압축된 시간으로 빠르게 진행한다. 최종 결과·그래프의 신뢰성을 위해 압력 decay 데이터 자체(시간 간격 m_arrRcp[0,3], 데이터 포인트 수)는 실제 측정과 동일한 형태로 생성한다.
- 블록별 Cell Pressure 설정값(SV)에서 시작해 순차적으로 감소하는 가상 압력 데이터를 만든다(초반은 완만하게 내려가 crossover 계산 윈도우(SV±10%) 확보 후 점차 빠르게 감소, 0.1bar 단위로 양자화하여 실제 센서 분해능을 흉내냄). m_dCellP가 0에 가까워지면 해당 블록 측정을 종료한다.
- cht_Main 그래프는 실제 측정과 동일하게 이 가상 데이터로 실시간 갱신되고, recipe 마지막 블록까지 전부 수행한다.
- 결과는 실제 측정과 동일하게 sql db(TB_EXPERIMENT/TB_RECIPE_BLOCK/TB_RESULT/TB_RAW_LOG)와 출력.xlsx에 저장하되, 시뮬레이션임을 구분할 수 있도록 m_sRawFName(및 출력.xlsx 파일명) 끝에 "_S"를 붙인다. 예: 실측 "260729a_Permeus" -> 시뮬레이션 "260729a_Permeus_S".
- btn_stop을 누르면 실제 작업과 동일하게 "일시정지/비상정지 공통 안전동작" 절에 따라 즉시 중단한다.

## Work Stop
측정중이던 작업을 멈추고, m_bDO01=0, m_bDO02=0, m_bDO03=0, m_bDO04=0을 만들어 vent 벨브는 열고 나머지 벨브는 잠근다. temp_Stop(), mot_Stop() 호출("일시정지/비상정지 공통 안전동작" 절 참고).

VN 1 : 질소벨브 (DO 01 = 1) open
VN 0 : 질소벨브 (DO 01 = 0) off

열고 Pressure Tank(AI 01) 압력값이 4.9bar 이상이면 벨브 잠금 (DO 01 = 0)

## process code
- \ref\process.pcs, \ref\ready.pcs 샘플코드 참고
- G코드와 M코드처럼 받아와서 공정 처리
- ready.pcs: 장비 Loading(전원 On) 시 실행하는 준비상태 점검 시퀀스
- process.pcs: btn_Start 시 recipe.rcp 실행 전 예비동작(퍼지) 시퀀스. 상단에 공정 기본값(예: DT 600 열평형 대기)을 정의한다.
DT 00 : Dwell Time (sec)
ST 00 : Set Temperature
PT 00 : Present Temperature
SPT 0.0 : Set Tank Pressure
SPC 0.0 : Set Cell Pressure
PTP 0.0 : Present Tank Pressure
PCP 0.0 : Present Cell Pressure
VN 0 : Valve Nitrogen On(1), Off(0) 
VH 0 : Valve Hydrogen On(1), Off(0)
VC 0 : Valve Cell On(1), Off(0)
VV 0 : Valve Vent Sol On(1), Off(0)
FR 0.0 : Pump Flow Rate (ml/min) 

## PDF 리포트
측정 종료 시 report_1~2.pdf 샘플의 공통 자동생성 템플릿 구조를 따라 PDF를 생성한다(라이브러리는 PdfSharp + MigraDoc — MIT 완전 오픈소스, 라이선스 비용 없음. 구현: PdfReportBuilder.cs, 차트는 ChartRenderer.cs가 WPF DrawingVisual로 직접 그려 PNG로 삽입, 한글 렌더링은 WindowsFontResolver.cs가 Malgun Gothic 폰트 파일을 직접 읽어 처리).
포함 섹션(1~7절):
1. 의뢰 정보 : org_name, contact, 측정일/보고일, operator
2. 분석 시료 정보 및 측정 조건 : membrane_name, thickness_um, 블록별 설정온도 목록, 측정방법/ΔP/가스/막상태/EOS
3. 측정 원리 및 방법 : PDM 설명 + Flux/Permeance/Permeability 산식 박스
4. 측정 결과 — 그래프 : Flux/Permeance/Permeability vs 온도(블록별 1점), 압력감쇠 원시곡선(블록별 오버레이 + SV±10% 창 음영)
5. 측정 결과 — 데이터 표 : sql.md result 테이블 전체 컬럼 대응(flux, permeance, permeability, dP, eos_model 등)
6. 안전성 검토(Anode H2) : flux 기반 xH2(%) = J / (J + i/4F) × 100 추정치를 전류밀도 0.2/1.0/2.0 A/cm²에서 계산, 2 vol% 도달 전류밀도 역산, LFL 4%/운전한계 2% 기준 표+그래프
7. 종합 의견 및 서명 : 자동 생성 요약문 + 분석자/검토자/승인자 표(검토자/승인자는 검토 워크플로가 없어 "-" 고정)
- report_1.pdf의 5.1(Nafion 상용막 대비 비교)는 비교 기준이 되는 참조 데이터가 없어 제외한다.
- 파일명은 m_sRawFName 기준, 저장 위치는 "파일 저장 경로" 절 참고. WorkEngine.RunSimulatedAsync가 출력.xlsx 저장 직후 PDF를 생성한다.
