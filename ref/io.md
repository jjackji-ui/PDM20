DO 01 : sol N2 
DO 02 : sol H2
DO 03 : sol Cell
DO 04 : sol Vent
DO 05 : Cooling Fan (not linked to heater/CH1 RUN)
DO 06 : LED R
DO 07 : LED G
DO 08 : LED B
DI 01 : Emg
DI 02 : Door
DI 03 : Pump water check
AI 01 : Pressure Tank
AI 02 : Pressure Cell

Temp set
Tc1, tc2 current temp
Ssr heater
Door open → heater, fan off
Motor speed, min max set
Motor cw ccw
Emg → heater, pump, sol power off, beep on(DO 하드웨어 아님 - PC 내장 스피커 소리로 대체, sw.md 참고)
Vent, cel sol no, other nc, DIi in
Loading
N2 on, tank p check ? N2 error, (수소는 신터디스크 있어 확인 안cell p check ok, h2 check), temp check, emg, door check, pump water check
LED: Ready - white(green), error-orange, working-blue, EMG-Red
