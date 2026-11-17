namespace PDM10.App.Hardware;

// DM420PR 스텝모터(펌프) 드라이버. agents.md: m_iDtSetPump(ml/m, 1~50 범위) -> rpm 구간별 선형보간.
// 방향: Dry=CCW(음수 rpm), Wet=CW(양수 rpm).
public class Dm420prClient(Rs485Bus bus)
{
    public void SetSpeed(double mlPerMin, bool isWet)
    {
        int rpm = PumpRpmConverter.MlPerMinToRpm(mlPerMin);
        short signedRpm = (short)(isWet ? rpm : -rpm); // Wet=CW(+), Dry=CCW(-)

        bus.ExecuteTransaction(() =>
        {
            bus.WriteSingleRegister(DM420PR_Params.SlaveAddr, DM420PR_Params.REG_MOTION_CMD, DM420PR_Params.CMD_SPEED_MODE);
            bus.WriteSingleRegister(DM420PR_Params.SlaveAddr, DM420PR_Params.REG_JOG_SPEED, unchecked((ushort)signedRpm));
            bus.WriteSingleRegister(DM420PR_Params.SlaveAddr, DM420PR_Params.REG_MOTION_CMD, DM420PR_Params.CMD_RUN);
        });
    }

    public void Stop()
    {
        bus.ExecuteTransaction(() =>
        {
            bus.WriteSingleRegister(DM420PR_Params.SlaveAddr, DM420PR_Params.REG_MOTION_CMD, DM420PR_Params.CMD_SPEED_MODE);
            bus.WriteSingleRegister(DM420PR_Params.SlaveAddr, DM420PR_Params.REG_MOTION_CMD, DM420PR_Params.CMD_STOP);
        });
    }
}
