#화면구성

- 화면 크기는 1024x600을 유지

##화면 구성

- 화면 구성
- 화면 크기는 1024x600을 유지
- mainWin : 메인 화면으로 백그라운드에서 계속 동작함. 크기는 1024x600 으로 왼쪽은 동작을 나타내고 작업화면으로 userControl 서브 화면이 배치되고 크기는 907x600, 오른쪽은 userControl로 이동하는 버튼이 배치되는 메인 조작바로 117x600 임. 
메인 조작바의 btn_Rcp을 누르면 userC_Rcp, btn_Hst을 누르면 userC_Hst, btn_DT를 누르면 userC_DT의 userControl이 왼쪽 최 상단에 배치됨
- UI 화면 전환 방식은 **Visibility 속성 전환을 사용해** UserControl을 미리 생성해 두고 Visibility Visible/Collapsed) 속성으로 전환하는 방식을 사용하고, MVVM 패턴의 `ContentControl` 바인딩을 활용하여 구현
	: cht_Main은 m_di02의 값을 실시간 표시, 세로는 압력, 가로는 시간으로 작업시작시(btn_Start 눌렀을 때) 저장을 시작하고 정지될때(btn_Stop을 눌렀을 때) 기록이 중지되고 출력.xlsx(m_sRawFName.xlsx)의 raw 시트에 저장됨(구 str_expFileName.csv, \ref\sw.md 참고), 그래프 끝의 상단에 현재 압력을 표시 
	: 메인 화면의 레시피 요약 패널은 기본적으로 접혀 있으며 햄버거 버튼으로 열고 닫는다. 패널이 닫히면 cht_Main이 사용 가능한 가로 공간까지 확장되고, 열면 기존 차트 크기로 돌아간다. 토글 버튼은 차트 상단에서 아래로 30px 이동하며, 접힌 상태에서는 차트와 같은 배경색, 펼친 상태에서는 흰색 배경으로 표시한다.
	: 펼친 레시피 요약 패널에는 Pressure Tolerance 콤보박스(±0.1~±0.5bar, 기본 ±0.3bar)를 표시한다. 변경값은 info.pcs에 저장해 다음 실행 시 복원하며, 측정과 계산에 함께 적용한다.
- userC_Rcp : btn_Rcp를 누르면 왼쪽에 보이는 view로 프로세스를 진행하는 Recipe를 생성, 수정하는 view임
	: recipe block은 최대 10개까지 등록 가능(recipe.rcp 포맷과 동일, \ref\sw.md "recipe code" 절 참고)
	: membrane Thickness/Diameter는 소수점 5자리까지 입력 가능한 자유 입력값이며, 입력한 값을 보정 없이 그대로 실측 두께/지름으로 사용한다(구 15/25/50mm 3종 규격 보정 방식은 폐기, \ref\sql.md area_m2 계산 참고)
	: MBR Diameter 위치에 Cell Type 콤보박스를 두고 D:\System\cell.pcs의 '/' 앞 이름을 표시한다. 선택한 이름은 콤보박스 내부에서 가로·세로 가운데 정렬하고, 드롭다운 화살표는 크게 표시한다. 프리셋을 선택하면 '/' 뒤 첫 숫자를 MBR Diameter(mm), ',' 뒤 숫자를 Cell Volume(ml)에 적용하며, Manual 선택 시에만 두 값을 직접 편집할 수 있다. 콤보박스 선택값은 recipe.rcp에 저장하고 다음 실행 시 복원한다. 이전 recipe처럼 Cell Type 값이 없는 경우 지름/부피가 일치하는 프리셋을 자동 선택한다. Material Type 표시는 Material Name으로 바꾸고 Manufacturer 입력란은 화면에서 제거한다.
	: 온도 입력은 min=25, max=85(℃) 범위, 압력센서 측정범위는 0~10bar이며 공정 압력 설정은 안전 상한인 9.5bar를 초과하면 저장/시작을 막고 안내 메시지를 표시
	: tab_rcpList의 블록 탭은 실제 등록된 블록 수만큼만 표시(항상 10개를 채우지 않음). 탭을 눌러 편집할 블록을 전환할 수 있고,
	  전환 시점 및 블록 추가/Dry-Wet 토글/저장 시점마다 Dry 블록(저온→고온) 우선, 그 다음 Wet 블록(저온→고온) 순으로 자동 정렬해
	  화면에 보여주고 저장한다(recipe.rcp 원본 샘플도 이 순서로 정렬되어 있음).
	: mainWin pn_subRcp에서는 현재 실행 중(또는 선택된) 블록의 Temp 값을 다른 항목보다 크게(FontSize 34) 표시해 강조한다.
	: tab_rcpList 아래 Recipe Block 상세는 tab_rcpList와 같은 순서로 블록마다 1열씩 배치되며, 활성 블록만
	  tb_rcpTemp/tb_rcpPres/tog_rcpDW(+삭제 버튼)를 크게 편집 가능한 형태로 보여주고 나머지는 컴팩트 미리보기로
	  표시한다(ui.pdf 8~14p 배치). btn_rcpBlPlus로 블록을 추가하면 새 블록이 즉시 활성화되어 온도/압력/Dry-Wet이
	  같이 나타난다(초기값 온도30/압력5/Wet).
	: pn_Keypad(온스크린 키보드)는 btn_rcpFileNew/Open/Save 버튼 바로 아래, 화면 오른쪽 끝에 정렬 배치한다(ui.pdf 배치).
	: 앱 시작 시 직전 recipe(info.pcs LastRecipeName)를 우선 로드하고, 없거나 로드 실패하면 디폴트 recipe(이름 "Default",
	  Thickness 2um/Diameter 50mm/Interval 20s, 블록 4개: 30℃-9bar-Dry/60℃-9bar-Dry/30℃-9bar-Wet/60℃-9bar-Wet)를
	  자동 생성해 시작한다(sw.md "Loading" 절 참고). userC_Rcp는 화면이 다시 보일 때마다 mainWin의 현재 recipe
	  (AppState.CurrentRecipe)를 그대로 다시 불러와 항상 최신 상태를 반영한다.
- userC_Hst : btn_Hst를 누르면 왼쪽에 보이는 view로 과거 실험(측정) 이력을 조회하는 view임
	: TB_EXPERIMENT 기준 과거 실험 목록을 표시(exp_date, exp_id, recipe_name, membrane_name, operator 등)하고, 목록에서 하나를 선택하면 해당 실험의 출력.xlsx(raw/result 시트) 데이터를 불러와 그래프와 표로 재조회 가능
	: btn_hstFileOpen(cht_Hst 우상단, ui.pdf 15~16p)은 DB 목록과 별개로 \Output 폴더의 출력.xlsx를 직접 열어
	  raw/recipe/result 시트를 읽어 조회하는 보조 경로 - DB에 없는 파일(백업, 타 장비 결과 등)도 열람 가능.
	  단 xlsx에는 실험 헤더(org_name/operator 등)가 없어(sw.md 3시트 구성) 요약은 파일명과 결과값 위주로 표시.
	: 왼쪽 패널 상단에 A(Data)/B(History-Log) 토글 아이콘 2개가 있고, 선택된 아이콘만 파란 배경으로 표시한다.
	  중앙 제목은 A 선택 시 "History", B 선택 시 "Log"로 표시한다. A(기본)는 위 설명대로 기존 실험
	  목록+오른쪽 메인 패널이고, B를 누르면 왼쪽 목록이 TB_EVENT_LOG에 기록이 있는 날짜 목록으로,
	  오른쪽 메인 패널은 그 날짜의 History/Log(시간순 "HH:mm:ss  내용", 사용자 이벤트/장비 이벤트를
	  짧은 영어 문장으로 기록, TB_EVENT_LOG 참고)로 바뀐다.
	: A(Data) 모드의 오른쪽 헤더에 C(Chart)/D(Excel) 토글 버튼이 있다 - C(기본)는 기존 압력감쇠 차트,
	  D는 선택한 실험의 출력.xlsx를 XlsxViewerWindow와 동일한 방식(ClosedXML, 시트별 DataGrid)으로
	  차트와 같은 크기에 맞춰 화면 안에 그대로 보여준다.
- userC-DT : btn_DT를  누르면 왼쪽에 보이는 view로 시스템에 사용되는 하드웨어의 정보를 보여주고 제어하는 view로 485통신을 통한 모터펌프와 온도컨트롤로, ARIO C-MT를 통해 들어오는 AI, DI, DO 정보를 보여주고 제어
- 메인 메뉴 버튼
- btn_Main, btn_Start, btn_Stop는 토글로 위치와 크기는 Canvas.Left="924" Canvas.Top="20" Width="76" Height="76”이며, 현재 화면이 Main이고 작업가능하다면 btn_start가 활성화, 작업중이면 btn_Stop이 활성화, 다른창에 있다면 btn_Main이 활성화 된다.
- btn_Start를 클릭시 작업 셋팅 공정이 진행되고 Recipe파일에 따라 작업이 진행되고 내용은 cht_Main에 표시된다.
-btn_Stop은 실험 중 중지할 수 있는 버튼으로 btn_Start를 누른 후 활성화 됨
-btn_Rcp의 위치와 크기는 Canvas.Left="924" Canvas.Top="102" Width="76" Height="76”이며, 클릭시 userC_Rcp View 속성을 Visible로 하여 mainWin 위에 띄움
-btn_Hst의 위치와 크기는 Canvas.Left="924" Canvas.Top="188" Width="76" Height="76”이며, 클릭시 userC_Hst View 속성을 Visible로 하여 mainWin 위에 띄
-btn_DT의 위치와 크기는 Canvas.Left="924" Canvas.Top="382" Width="76" Height="76”이며, 클릭시 userC_DT View 속성을 Visible로 하여 mainWin 위에 띄
-btn_Pow의 위치와 크기는 Canvas.Left="924" Canvas.Top="492" Width="76" Height="76”이며, 클릭시 팝업창을 띄워 "Do you want to shut down the system?” 메시지를 띄우고 "SHUT DOWN” 버튼을 누르면 프로그램이 종료되고 PC 전원을 끄고, "CANCEL”을 누르면 취소하고 팝업창이 닫힌다
-