"""
PERMEUS — H2 crossover compute engine (Pressure Decay Method).

Python port of Crossover_analysis.m, parameterized so that all metadata
(area, volume, thickness, temperature) is passed in from the database/UI
instead of being hard-coded. This is the function the web backend calls.

Pipeline:  raw P(t)  ->  plateau midpoints (sensor is quantized ~0.1 bar)
           ->  high-pressure H2 EOS  ->  moles(t)
           ->  linear slope dn/dt over a pressure window  ->  flux
           ->  permeance (GPU)  ->  permeability (barrer)
"""
import numpy as np
import pandas as pd
from scipy.optimize import brentq

# High-pressure H2 EOS constants (Fu-Shui; cf. 2021 IJHE 46, 15135)
TC, PC, VC, ZC = 33.19, 13.13, 0.0641, 0.30499
GPU_SI = 3.35e-10          # 1 GPU = 3.35e-10 mol m^-2 s^-1 Pa^-1


def _reduced_volume(P_abs_bar, T_K):
    """Solve the EOS for reduced molar volume Vr at given absolute pressure."""
    Tr = T_K / TC
    Pr = P_abs_bar / PC
    f = lambda Vr: (Tr / (ZC * (Vr + 0.13636) - 1/8)
                    - (27/64) / (np.sqrt(Tr) * ZC**2 * (Vr + 0.13636)**2)) - Pr
    return brentq(f, 0.42, 1e6)          # bracket sits above the EOS pole


def _moles(P_abs_bar, T_K, volume_dm3):
    Vr = np.array([_reduced_volume(P, T_K) for P in np.atleast_1d(P_abs_bar)])
    return volume_dm3 / (Vr * VC)        # n = V_system / molar_volume


def compute_crossover(csv_path, *, area_m2, volume_dm3, thickness_um,
                      temperature_C, p_offset_bar=1.0,
                      window_gauge_bar=(4.5, 5.5), interval_s=20.0,
                      skiprows=2, pressure_col=2):
    """Return flux / permeance / permeability for one pressure-decay run.

    Parameters come from TB_EXPERIMENT (metadata); only csv_path is the raw file.
    """
    T_K = temperature_C + 273.15

    # --- read raw pressure trace -------------------------------------------
    df = pd.read_csv(csv_path, skiprows=skiprows, header=None)
    P_gauge = df.iloc[:, pressure_col].astype(float).to_numpy()
    t_all = np.arange(len(P_gauge)) * interval_s

    # keep only the decay phase: drop the initial pressurization ramp by
    # starting at the (first) peak pressure. Flux is defined during decay.
    peak = int(np.argmax(P_gauge))
    P_gauge = P_gauge[peak:]
    t = t_all[peak:]
    P_abs = P_gauge + p_offset_bar

    # --- collapse quantized plateaus to their midpoints --------------------
    chg = np.where(np.diff(P_gauge) != 0)[0]
    if len(chg) < 2:
        raise ValueError("Not enough pressure transitions to fit a slope.")
    mid = [int(round(chg[0] / 2))]
    for j in range(1, len(chg)):
        mid.append(int(round((chg[j] + chg[j-1]) / 2)))
    mid = np.array(mid)
    tm, Pg_m, Pa_m = t[mid], P_gauge[mid], P_abs[mid]

    # --- slope of moles vs time over the reference pressure window ---------
    lo, hi = window_gauge_bar
    sel = (Pg_m >= lo) & (Pg_m <= hi)
    if sel.sum() < 2:
        raise ValueError(f"No data in window {window_gauge_bar} bar (gauge).")
    n = _moles(Pa_m[sel], T_K, volume_dm3)
    slope = np.polyfit(tm[sel], n, 1)[0]          # mol/s (negative = decay)

    flux_SI = abs(slope) / area_m2                 # mol m^-2 s^-1
    dP_Pa = float(np.mean(Pg_m[sel])) * 1e5        # driving Δp ≈ mean gauge P
    permeance_SI = flux_SI / dP_Pa                 # mol m^-2 s^-1 Pa^-1
    gpu = permeance_SI / GPU_SI
    barrer = gpu * thickness_um

    return {
        "flux_umol_m2_s": flux_SI * 1e6,
        "permeance_GPU": gpu,
        "permeability_barrer": barrer,
        "dP_bar": dP_Pa / 1e5,
        "n_points_in_window": int(sel.sum()),
        "T_C": temperature_C,
    }


if __name__ == "__main__":
    r = compute_crossover(
        "/mnt/user-data/uploads/RCM_50um_70oC.csv",
        area_m2=0.001257, volume_dm3=0.0751,
        thickness_um=50, temperature_C=70,
    )
    for k, v in r.items():
        print(f"{k:22s}: {v:.4f}" if isinstance(v, float) else f"{k:22s}: {v}")
