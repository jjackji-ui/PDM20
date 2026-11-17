#이 프로그램은 주식회사 퍼미어스에서 수소 분리막을 분석하고 크로스오버 현상을 예측하는 PDM 장비를 만들기 위한 시스템 프로그램 개발임

##본 장비의 기술은 \ref\막의 수소 투과율 측정 장치 및 방법 1020210061340A.pdf 의 특허내용을 바탕으로 하되, 분리막 분석(크로스오버) 계산 알고리즘은 \ref\crossover.py, \ref\intake.py 파이썬 코드를 1차 기준으로 한다. 특허문서는 이론적 배경 참고용이며, 특허와 파이썬 코드 내용이 다르면 파이썬 코드를 따른다.

측정 결과는 출력.xlsx (sheet1=result, sheet2=raw, sheet3=recipe 3개 시트 구성, 상세 규격은 \ref\sw.md 참고)의 sheet1(result)에 \ref\report_1.pdf, \ref\report_2.pdf, \ref\report_3.pdf 샘플과 같은 결과값을 최대한 보여주고, 측정이 끝나면 이와 같은 pdf레포트를 만든다. (※ raw.csv 개념은 폐기함 — CSV는 시트 구분이 불가능하므로 3시트 저장을 위해 xlsx 포맷으로 변경)

##프로그램은 아래의 규칙을 따른다.
- 프로그램 구조
- MVVM 구조로 작성
- 언어는 C#, WPF를 사용
- 데이터는 Sqlite에 저장하고 내용은 \ref\sql.md를 따름
- View(HMI) 크기는 1024x600이며 터치모니터를 사용하고 \ref\ui.md를 따름
- 이벤트 기반 구조로 500ms 마다 통신과 IO 정보를 읽어와서 해당 변수에 저장하고, 연결된 이벤트를 실행한다.
- RS-485 통신에서 address 1번은 펌프제어를 위한 모터 드라이버 구동을, address 2번은 온도 제어를 위한 컨트롤러를 수행하며, 두 통신이 충돌되지 않도록 순차적으로 명령을 수행하고, 이벤트로 인해 통신중 인터럽트를 해아한다면 기존 작업을 중지 후 수행하여 충돌 방지. 통신 재시도(3회)/타임아웃(3분)/단절시 알람 처리는 \ref\hw.md, 알람 발생시 일시정지 동작은 \ref\sw.md를 따름.
- TM-22CB 온도컨트롤러는 m_iPresTemp에 통신을 통해 받은 현재값을 저장, m_iDtSetTemp에 설정값을 저장, temp_Run, temp_Stop 명령을 통해 온도컨트롤러를 동작/정지하고, 온도의 min=25, max=85로 입력이나 동작시 절대적으로 이 범위에서 작업한다. 목표값 도달 판정 허용오차는 ±5%, 도달 타임아웃은 60분이며 상세는 \ref\sw.md를 따름. CH1만 사용하고 CH2는 예비(스페어)로 미사용한다.
- Fan(DO05)은 냉각용이다. 온도컨트롤러의 RUN/히터 가동 상태에 자동 연동하지 않으며, 수동 제어 및 WorkEngine의 냉각 구간에서만 켠다. 프로그램 시작 시 기본값은 OFF이다.
-DM420PR Motor Driver는 m_iDtSetPump에 분당 유량인 ml/M 값을 설정하고 mot_On, mot_Stop를 통해 동작과 정지를 실행, m_iDtSetPump는 분당 유량을 rpm으로 환산하는데, 50rpm=2.5ml/m, 100rpm=10ml/m, 500rpm=30ml/m, 800rpm=50ml/m 이 4개 실측 보정점은 원점(0,0)을 지나는 하나의 비례식으로는 맞지 않으므로, 아래 구간별 선형보간(piecewise linear) 표로 환산한다.
	0~50rpm 구간: 0.05 ml/m per rpm (원점 0,0 기준)
	50~100rpm 구간: 0.15 ml/m per rpm
	100~500rpm 구간: 0.05 ml/m per rpm
	500~800rpm 구간: 0.0667 ml/m per rpm
  m_iDtSetPump는 ml/m으로 입력받아 위 표로 rpm 환산해서 모터를 돌리고 min=1ml/m, max=50ml/m으로 입력이나 동작 시 절대적으로 이 범위에서 작업한다(범위 초과 입력은 clamp).
-ARIO C-MT 네트워크(Modbus TCP) 통신을 통해 아날로그와 Digital 정보를 500ms 간격으로 받아오고, 받아온 데이터는 m_AI01, m_AI02(아날로그 입력 2채널), m_DI01, m_DI02, m_DI03, m_DI04(디지털 입력 4채널)에 저장하고 디지털 셋팅한 값은 m_DO01, m_DO02, m_DO03, m_DO04, m_DO05, m_DO06, m_DO07, m_DO08(디지털 출력 8채널)에 저장한다. AI는 4mA=0bar, 20mA=10bar로 선형 환산하며 상세 계산식은 \ref\hw.md를 따름.

##하드웨어 구성은 아래와 같다.
- 하드웨어 구성
-ARIO-C-MT Modbus TCP 커플러 통신모듈
-ARIO-S-AI02C2 아날로그 입력 모듈 (전류, 2채널) slot 1
-ARIO-S-DI04N 디지털 입력 모듈 (4점, NPN) slot 2
-ARIO-S-DO08N 디지털 출력 모듈 (8점, NPN) slot 3
-TM-22CB 온도조절기 RS-485 address2 (CH1만 사용, CH2 예비)
-DM420PR Motor Driver RS-485 address1
- 하드웨어의 통신과 연결은 \ref\hw.md 를 따른다

## 프로그램을 만드는 md 파일과 기타 관련된 자료들은 아래와 같다.
hw.md ; hw 구성정보와 설정
ui.md ; 화면 구성
io.md ; hw io 구성 정보
sql.md ; sql 생성, 저장 
sw.md ; 변수 정의와 프로그램 구동
