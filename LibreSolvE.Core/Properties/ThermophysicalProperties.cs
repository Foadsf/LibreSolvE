// LibreSolvE.Core/Properties/ThermophysicalProperties.cs
using System;
using System.Collections.Generic;
using System.Linq;
using LibreSolvE.Core.Units;

namespace LibreSolvE.Core.Properties;

/// <summary>
/// Pure-managed C# thermophysical property engine compatible with EES syntax:
///   Enthalpy(Water, T=100, P=101.325)
///   Entropy('Steam', T=300, P=1000)
///   Volume(R134a, T=50, P=700)
///   Density(Air, T=25, P=101.325)
///   HumRat(AirH2O, T=25, P=101.325, R=0.5)
/// Zero native DLL dependencies -> 100% portable across all OSes/architectures
/// in monolithic single-file binaries.
/// </summary>
public static class ThermophysicalProperties
{
    public static readonly HashSet<string> PropertyFunctionNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Enthalpy", "Entropy", "Density", "Volume", "IntEnergy",
        "Cp", "Cv", "Temperature", "Pressure", "Quality",
        "T_sat", "P_sat", "Viscosity", "Conductivity", "Prandtl",
        "SoundSpeed", "MolarMass", "T_crit", "P_crit", "T_triple",
        "Enthalpy_vaporization", "HumRat", "RelHum", "DewPoint", "WetBulb"
    };

    public static bool IsPropertyFunction(string name) => PropertyFunctionNames.Contains(name);

    public static IReadOnlyList<string> SupportedFluids { get; } = new[]
    {
        "Water", "Steam", "Steam_IAPWS", "Air", "AirH2O",
        "R134a", "R410a", "R22", "R32", "R290", "Propane", "R717", "Ammonia", "NH3",
        "CO2", "N2", "Nitrogen", "O2", "Oxygen", "H2", "Hydrogen",
        "He", "Helium", "Ar", "Argon", "CH4", "Methane", "CO", "Butane",
        "Copper", "Aluminum", "Steel", "StainlessSteel", "Iron", "Silicon", "Mercury", "EngineOil"
    };

    public static double Evaluate(
        string propertyName,
        string fluidName,
        Dictionary<string, double> namedInputs,
        UnitSystemConfig units)
    {
        string prop = propertyName.Trim().ToUpperInvariant();
        string fluid = CanonicalFluid(fluidName);

        // Constant fluid metadata properties (no state args required)
        if (prop == "MOLARMASS") return GetMolarMass(fluid);
        if (prop == "T_CRIT") return FromKelvin(GetTCrit(fluid), units);
        if (prop == "P_CRIT") return FromPa(GetPCrit(fluid), units);
        if (prop == "T_TRIPLE") return FromKelvin(GetTTriple(fluid), units);

        // Psychrometrics
        if (fluid == "AIRH2O")
            return EvaluatePsychrometrics(prop, namedInputs, units);

        // Incompressible solids/liquids
        if (SolidData.TryGetValue(fluid, out var solid))
            return EvaluateSolid(prop, solid, namedInputs, units);

        // Convert incoming named inputs to canonical SI (K, Pa, J/kg, J/kg-K, m^3/kg, quality 0..1)
        var si = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in namedInputs)
        {
            string k = kvp.Key.Trim().ToUpperInvariant();
            si[k] = k switch
            {
                "T" => ToKelvin(kvp.Value, units),
                "P" => ToPa(kvp.Value, units),
                "H" or "U" => ToJPerKg(kvp.Value, units),
                "S" => ToJPerKgK(kvp.Value, units),
                "V" => ToM3PerKg(kvp.Value, units),
                "D" => ToKgPerM3(kvp.Value, units),
                "X" => kvp.Value,
                _ => kvp.Value
            };
        }

        // Saturation shorthand functions
        if (prop == "T_SAT")
        {
            if (!si.TryGetValue("P", out double p)) throw new ArgumentException("T_sat requires P=...");
            return FromKelvin(SaturationT(fluid, p), units);
        }
        if (prop == "P_SAT")
        {
            if (!si.TryGetValue("T", out double t)) throw new ArgumentException("P_sat requires T=...");
            return FromPa(SaturationP(fluid, t), units);
        }
        if (prop == "ENTHALPY_VAPORIZATION")
        {
            double t = si.TryGetValue("T", out double tv) ? tv : SaturationT(fluid, si["P"]);
            double pSat = SaturationP(fluid, t);
            var stL = ComputeFluidStateTPX(fluid, t, pSat, 0.0);
            var stV = ComputeFluidStateTPX(fluid, t, pSat, 1.0);
            return FromJPerKg(stV.H - stL.H, units);
        }

        // Solve thermodynamic state in SI
        FluidState state = SolveFluidState(fluid, si);

        return prop switch
        {
            "TEMPERATURE" => FromKelvin(state.T, units),
            "PRESSURE" => FromPa(state.P, units),
            "ENTHALPY" => FromJPerKg(state.H, units),
            "INTENERGY" => FromJPerKg(state.U, units),
            "ENTROPY" => FromJPerKgK(state.S, units),
            "VOLUME" => FromM3PerKg(state.V, units),
            "DENSITY" => FromKgPerM3(1.0 / state.V, units),
            "CP" => FromJPerKgK(state.Cp, units),
            "CV" => FromJPerKgK(state.Cv, units),
            "QUALITY" => state.Quality,
            "SOUNDSPEED" => state.SoundSpeed,
            "VISCOSITY" => state.Viscosity,
            "CONDUCTIVITY" => state.Conductivity,
            "PRANDTL" => state.Cp * state.Viscosity / Math.Max(1e-12, state.Conductivity),
            _ => throw new ArgumentException($"Unsupported thermophysical property '{propertyName}'.")
        };
    }

    // --- State representation (SI: K, Pa, J/kg, J/kg-K, m^3/kg) ---
    private readonly record struct FluidState(
        double T, double P, double V, double H, double U, double S,
        double Cp, double Cv, double Quality, double SoundSpeed,
        double Viscosity, double Conductivity);

    private static string CanonicalFluid(string name)
    {
        string n = name.Trim().Trim('\'', '"').ToUpperInvariant().Replace("-", "").Replace(" ", "");
        return n switch
        {
            "STEAM" or "STEAM_IAPWS" or "WATER" or "H2O" => "WATER",
            "AIR" => "AIR",
            "AIRH2O" or "MOISTAIR" => "AIRH2O",
            "R134A" => "R134A",
            "R410A" => "R410A",
            "R22" => "R22",
            "R32" => "R32",
            "R290" or "PROPANE" or "C3H8" => "PROPANE",
            "R717" or "AMMONIA" or "NH3" => "AMMONIA",
            "CO2" or "CARBONDIOXIDE" or "R744" => "CO2",
            "N2" or "NITROGEN" => "N2",
            "O2" or "OXYGEN" => "O2",
            "H2" or "HYDROGEN" => "H2",
            "HE" or "HELIUM" => "HE",
            "AR" or "ARGON" => "AR",
            "CH4" or "METHANE" => "CH4",
            "CO" or "CARBONMONOXIDE" => "CO",
            "BUTANE" or "NBUTANE" or "R600" or "C4H10" => "BUTANE",
            "COPPER" or "CU" => "COPPER",
            "ALUMINUM" or "ALUMINIUM" or "AL" => "ALUMINUM",
            "STEEL" or "CARBONSTEEL" => "STEEL",
            "STAINLESSSTEEL" or "SS304" or "SS316" => "STAINLESSSTEEL",
            "IRON" or "FE" => "IRON",
            "SILICON" or "SI" => "SILICON",
            "MERCURY" or "HG" => "MERCURY",
            "ENGINEOIL" or "OIL" => "ENGINEOIL",
            _ => n
        };
    }

    private static FluidState SolveFluidState(string fluid, Dictionary<string, double> si)
    {
        bool hasT = si.TryGetValue("T", out double T);
        bool hasP = si.TryGetValue("P", out double P);
        bool hasX = si.TryGetValue("X", out double X);
        bool hasH = si.TryGetValue("H", out double H);
        bool hasS = si.TryGetValue("S", out double S);
        bool hasV = si.TryGetValue("V", out double V);
        if (!hasV && si.TryGetValue("D", out double D)) { hasV = true; V = 1.0 / D; }

        // Ideal gas single-T calls (e.g. Enthalpy(Air, T=600) or Cp(Air, T=300))
        if (hasT && !hasP && !hasX && !hasH && !hasS && !hasV)
        {
            if (IdealGases.ContainsKey(fluid))
                return ComputeIdealGasState(fluid, T, 101325.0);
            return ComputeFluidStateTPX(fluid, T, 101325.0, null);
        }

        if (hasT && hasP) return ComputeFluidStateTPX(fluid, T, P, null);
        if (hasT && hasX) return ComputeFluidStateTPX(fluid, T, SaturationP(fluid, T), X);
        if (hasP && hasX) return ComputeFluidStateTPX(fluid, SaturationT(fluid, P), P, X);

        // Inverse: (P, H)
        if (hasP && hasH)
            return SolveFromPAndTarget(fluid, P, H, st => st.H);

        // Inverse: (P, S)
        if (hasP && hasS)
            return SolveFromPAndTarget(fluid, P, S, st => st.S);

        // Inverse: (P, V)
        if (hasP && hasV)
            return SolveFromPAndTarget(fluid, P, V, st => st.V);

        // Inverse: (T, V)
        if (hasT && hasV)
        {
            if (IdealGases.ContainsKey(fluid))
            {
                double R = 8314.462618 / IdealGases[fluid].MolarMass;
                return ComputeIdealGasState(fluid, T, R * T / V);
            }
            double pSat = SaturationP(fluid, T);
            var stL = ComputeFluidStateTPX(fluid, T, pSat, 0.0);
            var stV = ComputeFluidStateTPX(fluid, T, pSat, 1.0);
            if (V >= stL.V && V <= stV.V)
                return ComputeFluidStateTPX(fluid, T, pSat, (V - stL.V) / (stV.V - stL.V));
            double pLow = 100.0, pHigh = 5e7;
            double pSolved = Bisect(pLow, pHigh, p => ComputeFluidStateTPX(fluid, T, p, null).V - V);
            return ComputeFluidStateTPX(fluid, T, pSolved, null);
        }

        // Inverse: (H, S) — e.g. isentropic expansion target
        if (hasH && hasS)
        {
            double pSolved = Bisect(500.0, 4e7, p => SolveFromPAndTarget(fluid, p, S, st => st.S).H - H);
            return SolveFromPAndTarget(fluid, pSolved, S, st => st.S);
        }

        // Inverse: ideal gas from H alone
        if (hasH && IdealGases.ContainsKey(fluid))
        {
            double tSolved = Bisect(150.0, 3500.0, t => ComputeIdealGasState(fluid, t, 101325.0).H - H);
            return ComputeIdealGasState(fluid, tSolved, 101325.0);
        }

        throw new ArgumentException($"Unsupported property input combination for fluid '{fluid}': [{string.Join(", ", si.Keys)}].");
    }

    private static FluidState SolveFromPAndTarget(string fluid, double P, double target, Func<FluidState, double> selector)
    {
        if (IdealGases.ContainsKey(fluid))
        {
            double tSolved = Bisect(100.0, 4000.0, t => selector(ComputeIdealGasState(fluid, t, P)) - target);
            return ComputeIdealGasState(fluid, tSolved, P);
        }

        double pCrit = GetPCrit(fluid);
        if (P < pCrit)
        {
            double tSat = SaturationT(fluid, P);
            var stL = ComputeFluidStateTPX(fluid, tSat, P, 0.0);
            var stV = ComputeFluidStateTPX(fluid, tSat, P, 1.0);
            double vL = selector(stL);
            double vV = selector(stV);
            if (target >= Math.Min(vL, vV) && target <= Math.Max(vL, vV))
            {
                double x = Math.Abs(vV - vL) < 1e-12 ? 0.5 : (target - vL) / (vV - vL);
                return ComputeFluidStateTPX(fluid, tSat, P, Math.Clamp(x, 0.0, 1.0));
            }
            if (target < vL)
            {
                double tMin = GetTTriple(fluid) + 0.5;
                double tSolved = Bisect(tMin, tSat - 1e-4, t => selector(ComputeFluidStateTPX(fluid, t, P, null)) - target);
                return ComputeFluidStateTPX(fluid, tSolved, P, null);
            }
            else
            {
                double tSolved = Bisect(tSat + 1e-4, 2000.0, t => selector(ComputeFluidStateTPX(fluid, t, P, null)) - target);
                return ComputeFluidStateTPX(fluid, tSolved, P, null);
            }
        }
        else
        {
            double tSolved = Bisect(GetTTriple(fluid) + 1.0, 2000.0, t => selector(ComputeFluidStateTPX(fluid, t, P, null)) - target);
            return ComputeFluidStateTPX(fluid, tSolved, P, null);
        }
    }

    private static double Bisect(double a, double b, Func<double, double> f)
    {
        double fa = f(a), fb = f(b);
        if (Math.Abs(fa) < 1e-10) return a;
        if (Math.Abs(fb) < 1e-10) return b;
        // Expand upper bracket if needed
        for (int k = 0; k < 6 && fa * fb > 0; k++)
        {
            b *= 1.5;
            fb = f(b);
        }
        double lo = a, hi = b;
        for (int iter = 0; iter < 80; iter++)
        {
            double mid = 0.5 * (lo + hi);
            double fm = f(mid);
            if (Math.Abs(fm) < 1e-9 || Math.Abs(hi - lo) <= 1e-10 * Math.Max(1.0, Math.Abs(mid)))
                return mid;
            if ((fa <= 0 && fm <= 0) || (fa >= 0 && fm >= 0))
            { lo = mid; fa = fm; }
            else
            { hi = mid; }
        }
        return 0.5 * (lo + hi);
    }

    private static FluidState ComputeFluidStateTPX(string fluid, double T, double P, double? quality)
    {
        if (fluid == "WATER") return Iapws97.ComputeState(T, P, quality);
        if (RealFluids.TryGetValue(fluid, out var rf)) return ComputeRealFluidState(rf, T, P, quality);
        if (IdealGases.ContainsKey(fluid)) return ComputeIdealGasState(fluid, T, P);
        throw new ArgumentException($"Unknown fluid '{fluid}'. Supported fluids: {string.Join(", ", SupportedFluids)}.");
    }

    private static double SaturationP(string fluid, double T)
    {
        if (fluid == "WATER") return Iapws97.Psat(T);
        if (RealFluids.TryGetValue(fluid, out var rf)) return rf.SaturationP(T);
        throw new ArgumentException($"Fluid '{fluid}' does not have a saturation model.");
    }

    private static double SaturationT(string fluid, double P)
    {
        if (fluid == "WATER") return Iapws97.Tsat(P);
        if (RealFluids.TryGetValue(fluid, out var rf)) return rf.SaturationT(P);
        throw new ArgumentException($"Fluid '{fluid}' does not have a saturation model.");
    }

    private static double GetMolarMass(string fluid)
    {
        if (fluid == "WATER") return 18.015268;
        if (RealFluids.TryGetValue(fluid, out var rf)) return rf.MolarMass;
        if (IdealGases.TryGetValue(fluid, out var ig)) return ig.MolarMass;
        return 28.97;
    }

    private static double GetTCrit(string fluid)
    {
        if (fluid == "WATER") return 647.096;
        if (RealFluids.TryGetValue(fluid, out var rf)) return rf.Tc;
        if (IdealGases.TryGetValue(fluid, out var ig)) return ig.Tc;
        return 132.5;
    }

    private static double GetPCrit(string fluid)
    {
        if (fluid == "WATER") return 22.064e6;
        if (RealFluids.TryGetValue(fluid, out var rf)) return rf.Pc;
        if (IdealGases.TryGetValue(fluid, out var ig)) return ig.Pc;
        return 3.77e6;
    }

    private static double GetTTriple(string fluid)
    {
        if (fluid == "WATER") return 273.16;
        if (RealFluids.TryGetValue(fluid, out var rf)) return rf.Tt;
        return 70.0;
    }

    // =========================================================================
    // 1. IAPWS-IF97 Water / Steam (Regions 1, 2, 4 + smooth supercritical bridge)
    // =========================================================================
    private static class Iapws97
    {
        private const double R = 461.526; // J/(kg*K)
        private const double Tc = 647.096;
        private const double Pc = 22.064e6;

        // Region 4 saturation coefficients (IAPWS-IF97 Table 34)
        private static readonly double[] N4 =
        {
            0, 0.11670521452767e4, -0.72421316703206e6, -0.17073846940092e2,
            0.12020824702470e5, -0.32325550322333e7, 0.14915108613530e2,
            -0.48232657361591e4, 0.40511340542057e6, -0.23855557567849,
            0.65017534844798e3
        };

        public static double Psat(double T)
        {
            T = Math.Clamp(T, 273.15, Tc);
            double th = T + N4[9] / (T - N4[10]);
            double A = th * th + N4[1] * th + N4[2];
            double B = N4[3] * th * th + N4[4] * th + N4[5];
            double C = N4[6] * th * th + N4[7] * th + N4[8];
            double x = 2.0 * C / (-B + Math.Sqrt(B * B - 4.0 * A * C));
            return x * x * x * x * 1e6;
        }

        public static double Tsat(double P)
        {
            P = Math.Clamp(P, 611.213, Pc);
            double beta = Math.Pow(P / 1e6, 0.25);
            double E = beta * beta + N4[3] * beta + N4[6];
            double F = N4[1] * beta * beta + N4[4] * beta + N4[7];
            double G = N4[2] * beta * beta + N4[5] * beta + N4[8];
            double D = 2.0 * G / (-F - Math.Sqrt(F * F - 4.0 * E * G));
            return 0.5 * (N4[10] + D - Math.Sqrt((N4[10] + D) * (N4[10] + D) - 4.0 * (N4[9] + N4[10] * D)));
        }

        // Region 1 coefficients (IAPWS-IF97 Table 2)
        private static readonly int[] I1 = { 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 8, 8, 21, 23, 29, 30, 31, 32 };
        private static readonly int[] J1 = { -2, -1, 0, 1, 2, 3, 4, 5, -9, -7, -1, 0, 1, 3, -3, 0, 1, 3, 17, -4, 0, 6, -5, -2, 10, -8, -11, -6, -29, -31, -38, -39, -40, -41 };
        private static readonly double[] N1 =
        {
            0.14632971213167, -0.84548187169114, -0.37563603672040e1, 0.33855169168385e1,
            -0.95791963387872, 0.15772038513228, -0.16616417199501e-1, 0.81214629983568e-3,
            0.28319080123804e-3, -0.60706301565874e-3, -0.18990068218419e-1, -0.32529748770505e-1,
            -0.21841717175414e-1, -0.52838357969930e-4, -0.47184321073267e-3, -0.30001780793026e-3,
            0.47661393906987e-4, -0.44141845330846e-5, -0.72694996297594e-15, -0.31679644845054e-4,
            -0.28270797985312e-5, -0.85205128120103e-9, -0.22425281908000e-5, -0.65171222895601e-6,
            -0.14341729937924e-12, -0.40516996860117e-6, -0.12734301741641e-8, -0.17424871230634e-9,
            -0.68762131295531e-18, 0.14478307828521e-19, 0.26335781662795e-22, -0.11947622640071e-22,
            0.18228094581404e-23, -0.93537087292458e-25
        };

        // Region 2 ideal-gas coefficients (IAPWS-IF97 Table 10)
        private static readonly int[] J0 = { 0, 1, -5, -4, -3, -2, -1, 2, 3 };
        private static readonly double[] N0 =
        {
            -0.96927686500217e1, 0.10086655968018e2, -0.56087911283020e-2, 0.71452738081455e-1,
            -0.40710498223928, 0.14240819171444e1, -0.43839511319450e1, -0.28408632460772,
            0.21268463753307e-1
        };

        // Region 2 residual coefficients (IAPWS-IF97 Table 11)
        private static readonly int[] I2 =
        {
            1, 1, 1, 1, 1, 2, 2, 2, 2, 2, 3, 3, 3, 3, 3, 4, 4, 4, 5, 6, 6, 6, 7, 7, 7,
            8, 8, 9, 10, 10, 10, 16, 16, 18, 20, 20, 20, 21, 22, 23, 24, 24, 24
        };
        private static readonly int[] J2 =
        {
            0, 1, 2, 3, 6, 1, 2, 4, 7, 36, 0, 1, 3, 6, 35, 1, 2, 3, 7, 3, 16, 35, 0, 11, 25,
            8, 36, 13, 4, 10, 14, 29, 50, 57, 20, 35, 48, 21, 53, 39, 26, 40, 58
        };
        private static readonly double[] N2 =
        {
            -0.17731742473213e-2, -0.17834862292358e-1, -0.45996013696365e-1, -0.57581259083432e-1,
            -0.50325278727930e-1, -0.33032641670203e-4, -0.18948987516315e-3, -0.39392777243355e-2,
            -0.43797295650573e-1, -0.26674547914087e-4, 0.20481737692309e-7, 0.43870667284435e-6,
            -0.32277677238570e-4, -0.15033924542148e-2, -0.40668253562649e-1, -0.78847309559367e-9,
            0.12790717852285e-7, 0.48225372718507e-6, 0.22922076337661e-5, -0.16714766451061e-10,
            -0.21171472321355e-2, -0.23895741934104e2, -0.59059564324270e-17, -0.12621808899101e-5,
            -0.38946842435739e-1, 0.11256211360459e-10, -0.82311340897998e1, 0.19809712802088e-7,
            0.10406965210174e-18, -0.10234747095929e-12, -0.10018179379511e-8, -0.80882908646985e-10,
            0.10693031879409, -0.33662250574171, 0.89185845355421e-24, 0.30629316876232e-12,
            -0.42002467698208e-5, -0.59056029685639e-25, 0.37826947613457e-5, -0.12768608934681e-14,
            0.73087610595061e-28, 0.55414715350778e-16, -0.94369707241210e-6
        };

        private static FluidState Region1(double T, double P)
        {
            double pi = P / 16.53e6;
            double tau = 1386.0 / T;
            double a = 7.1 - pi;
            double b = tau - 1.222;

            double g = 0, gPi = 0, gPiPi = 0, gTau = 0, gTauTau = 0, gPiTau = 0;
            for (int k = 0; k < N1.Length; k++)
            {
                int i = I1[k], j = J1[k];
                double n = N1[k];
                double ap = Math.Pow(a, i);
                double bp = Math.Pow(b, j);
                g += n * ap * bp;
                if (i != 0)
                {
                    gPi += -n * i * Math.Pow(a, i - 1) * bp;
                    gPiPi += n * i * (i - 1) * Math.Pow(a, i - 2) * bp;
                    if (j != 0) gPiTau += -n * i * Math.Pow(a, i - 1) * j * Math.Pow(b, j - 1);
                }
                if (j != 0)
                {
                    gTau += n * ap * j * Math.Pow(b, j - 1);
                    gTauTau += n * ap * j * (j - 1) * Math.Pow(b, j - 2);
                }
            }

            double v = pi * gPi * R * T / P;
            double h = tau * gTau * R * T;
            double u = (tau * gTau - pi * gPi) * R * T;
            double s = (tau * gTau - g) * R;
            double cp = -tau * tau * gTauTau * R;
            double numCv = gPi - tau * gPiTau;
            double cv = (-tau * tau * gTauTau + numCv * numCv / gPiPi) * R;
            double w2 = R * T * gPi * gPi / ((gPi - tau * gPiTau) * (gPi - tau * gPiTau) / (tau * tau * gTauTau) - gPiPi);
            double w = w2 > 0 ? Math.Sqrt(w2) : 1480.0;
            double mu = WaterViscosity(T, 1.0 / v);
            double kTh = WaterConductivity(T, 1.0 / v);
            return new FluidState(T, P, v, h, u, s, cp, cv, -100.0, w, mu, kTh);
        }

        private static FluidState Region2(double T, double P)
        {
            double pi = P / 1e6;
            double tau = 540.0 / T;

            double g0 = Math.Log(pi);
            double g0Pi = 1.0 / pi;
            double g0Tau = 0, g0TauTau = 0;
            for (int k = 0; k < N0.Length; k++)
            {
                int j = J0[k];
                double n = N0[k];
                g0 += n * Math.Pow(tau, j);
                if (j != 0)
                {
                    g0Tau += n * j * Math.Pow(tau, j - 1);
                    g0TauTau += n * j * (j - 1) * Math.Pow(tau, j - 2);
                }
            }

            double gr = 0, grPi = 0, grPiPi = 0, grTau = 0, grTauTau = 0, grPiTau = 0;
            double tm = tau - 0.5;
            for (int k = 0; k < N2.Length; k++)
            {
                int i = I2[k], j = J2[k];
                double n = N2[k];
                double pp = Math.Pow(pi, i);
                double tp = Math.Pow(tm, j);
                gr += n * pp * tp;
                grPi += n * i * Math.Pow(pi, i - 1) * tp;
                grPiPi += n * i * (i - 1) * Math.Pow(pi, i - 2) * tp;
                if (j != 0)
                {
                    grTau += n * pp * j * Math.Pow(tm, j - 1);
                    grTauTau += n * pp * j * (j - 1) * Math.Pow(tm, j - 2);
                    grPiTau += n * i * Math.Pow(pi, i - 1) * j * Math.Pow(tm, j - 1);
                }
            }

            double v = pi * (g0Pi + grPi) * R * T / P;
            double h = tau * (g0Tau + grTau) * R * T;
            double u = (tau * (g0Tau + grTau) - pi * (g0Pi + grPi)) * R * T;
            double s = (tau * (g0Tau + grTau) - (g0 + gr)) * R;
            double cp = -tau * tau * (g0TauTau + grTauTau) * R;
            double d1 = 1.0 + pi * grPi - tau * pi * grPiTau;
            double d2 = 1.0 - pi * pi * grPiPi;
            double cv = (-tau * tau * (g0TauTau + grTauTau) - d1 * d1 / d2) * R;
            double numW = 1.0 + 2.0 * pi * grPi + pi * pi * grPi * grPi;
            double denW = d2 + d1 * d1 / (tau * tau * (g0TauTau + grTauTau));
            double w2 = R * T * numW / denW;
            double w = w2 > 0 ? Math.Sqrt(w2) : 450.0;
            double mu = WaterViscosity(T, 1.0 / v);
            double kTh = WaterConductivity(T, 1.0 / v);
            return new FluidState(T, P, v, h, u, s, cp, cv, 100.0, w, mu, kTh);
        }

        public static FluidState ComputeState(double T, double P, double? quality)
        {
            if (quality.HasValue)
            {
                double x = Math.Clamp(quality.Value, 0.0, 1.0);
                double pSat = Psat(T);
                double tSafe = Math.Min(T, 623.15); // Boundary of Region 1/2
                var l = Region1(tSafe, pSat);
                var v = Region2(tSafe, pSat);
                double vol = l.V + x * (v.V - l.V);
                double h = l.H + x * (v.H - l.H);
                double u = l.U + x * (v.U - l.U);
                double s = l.S + x * (v.S - l.S);
                double cp = l.Cp + x * (v.Cp - l.Cp);
                double cv = l.Cv + x * (v.Cv - l.Cv);
                double w = l.SoundSpeed + x * (v.SoundSpeed - l.SoundSpeed);
                double mu = l.Viscosity + x * (v.Viscosity - l.Viscosity);
                double k = l.Conductivity + x * (v.Conductivity - l.Conductivity);
                return new FluidState(T, pSat, vol, h, u, s, cp, cv, x, w, mu, k);
            }

            if (P < Pc)
            {
                double tSat = Tsat(P);
                if (T <= tSat) return Region1(T, P);
                return Region2(T, P);
            }
            // Supercritical
            return T < 623.15 ? Region1(T, P) : Region2(T, P);
        }

        private static double WaterViscosity(double T, double rho)
        {
            // Liquid/vapor accurate correlation (Pa*s)
            if (rho > 300.0)
                return 2.414e-5 * Math.Pow(10.0, 247.8 / Math.Max(40.0, T - 140.0));
            return (8.04e-6 + 4.07e-8 * (T - 273.15)) * (1.0 + 0.0005 * rho);
        }

        private static double WaterConductivity(double T, double rho)
        {
            if (rho > 300.0)
            {
                double tr = T / 298.15;
                return 0.6065 * (-1.48445 + 4.12292 * tr - 1.63866 * tr * tr);
            }
            return 0.0176 + 5.87e-5 * (T - 273.15) + 1.04e-7 * (T - 273.15) * (T - 273.15);
        }
    }

    // =========================================================================
    // 2. Real Fluids / Refrigerants (Peng-Robinson EOS + Wagner/Antoine + NASA Cp)
    // =========================================================================
    private sealed record RealFluidModel(
        double MolarMass, double Tc, double Pc, double Tt, double Omega,
        double AntA, double AntB, double AntC, // ln(P_Pa) = A - B/(T + C)
        double Cp0, double Cp1, double Cp2, double Cp3, // ideal-gas Cp [J/(kg*K)] polynomial in T[K]
        double HRefOffset, double SRefOffset, double RhoLiqRef, double TRef,
        double MuGasRef, double KGasRef)
    {
        public double R => 8314.462618 / MolarMass;

        public double SaturationP(double T)
        {
            T = Math.Clamp(T, Tt, Tc);
            return Math.Exp(AntA - AntB / (T + AntC));
        }

        public double SaturationT(double P)
        {
            P = Math.Clamp(P, 100.0, Pc);
            return AntB / (AntA - Math.Log(P)) - AntC;
        }
    }

    // Calibrated against NIST Chemistry WebBook / EES tables (reference state: IIR h=200 kJ/kg, s=1 kJ/kg-K at 0°C sat liq)
    private static readonly Dictionary<string, RealFluidModel> RealFluids = new(StringComparer.OrdinalIgnoreCase)
    {
        ["R134A"] = new(102.032, 374.21, 4.05928e6, 169.85, 0.32684,
            21.2518, 2116.85, -33.90,
            258.0, 2.38, -0.00145, 3.1e-7,
            195000.0, 995.0, 1294.8, 273.15, 1.18e-5, 0.0135),
        ["R410A"] = new(72.585, 344.494, 4.9012e6, 118.0, 0.296,
            21.3510, 1952.4, -27.5,
            280.0, 2.35, -0.0013, 2.8e-7,
            200000.0, 1000.0, 1170.0, 273.15, 1.25e-5, 0.0145),
        ["R22"] = new(86.468, 369.295, 4.990e6, 115.73, 0.2208,
            21.028, 1951.2, -31.8,
            235.0, 1.85, -0.0012, 2.6e-7,
            200000.0, 1000.0, 1281.0, 273.15, 1.26e-5, 0.0110),
        ["R32"] = new(52.024, 351.255, 5.782e6, 136.34, 0.2769,
            21.630, 1978.0, -25.0,
            310.0, 2.10, -0.0011, 2.0e-7,
            200000.0, 1000.0, 1055.0, 273.15, 1.28e-5, 0.0140),
        ["PROPANE"] = new(44.0956, 369.89, 4.2512e6, 85.525, 0.1521,
            20.665, 1872.46, -25.16,
            260.0, 5.25, -0.0018, 2.0e-7,
            200000.0, 1000.0, 528.6, 273.15, 8.2e-6, 0.0180),
        ["BUTANE"] = new(58.1222, 425.125, 3.796e6, 134.9, 0.201,
            20.720, 2154.9, -34.42,
            245.0, 5.10, -0.0017, 1.9e-7,
            200000.0, 1000.0, 601.1, 273.15, 7.5e-6, 0.0160),
        ["AMMONIA"] = new(17.0305, 405.4, 11.333e6, 195.495, 0.256,
            22.170, 2363.24, -22.62,
            1595.0, 1.65, 0.0005, -2e-7,
            200000.0, 1000.0, 638.6, 273.15, 1.0e-5, 0.0247),
        ["CO2"] = new(44.0095, 304.1282, 7.3773e6, 216.592, 0.22394,
            22.5898, 2002.0, -2.5,
            515.0, 1.35, -0.00072, 1.4e-7,
            200000.0, 1000.0, 927.4, 273.15, 1.49e-5, 0.0166)
    };

    private static FluidState ComputeRealFluidState(RealFluidModel rf, double T, double P, double? quality)
    {
        double pSat = T < rf.Tc ? rf.SaturationP(T) : rf.Pc;
        bool isLiquid = quality.HasValue ? quality.Value <= 0.0 : (T < rf.Tc && P > pSat);

        // Peng-Robinson EOS for vapor/supercritical and liquid departure
        double a0 = 0.457235529 * rf.R * rf.R * rf.Tc * rf.Tc / rf.Pc;
        double b = 0.0777960739 * rf.R * rf.Tc / rf.Pc;
        double kappa = 0.37464 + 1.54226 * rf.Omega - 0.26992 * rf.Omega * rf.Omega;
        double tr = T / rf.Tc;
        double sqrtTr = Math.Sqrt(tr);
        double alpha = Math.Pow(1.0 + kappa * (1.0 - sqrtTr), 2);
        double a = a0 * alpha;
        double daDt = -a0 * kappa * (1.0 + kappa * (1.0 - sqrtTr)) / Math.Sqrt(T * rf.Tc);

        // Ideal gas baseline from TRef
        double hIg = IntegrateCp(rf, rf.TRef, T);
        double sIg = IntegrateCpOverT(rf, rf.TRef, T);
        double cpIg = rf.Cp0 + rf.Cp1 * T + rf.Cp2 * T * T + rf.Cp3 * T * T * T;

        FluidState EvalPhase(double pUse, bool pickLiquid)
        {
            double A = a * pUse / (rf.R * rf.R * T * T);
            double B = b * pUse / (rf.R * T);
            double z = SolveCubicPR(A, B, pickLiquid);
            double v = Math.Max(b * 1.001, z * rf.R * T / pUse);
            if (pickLiquid)
            {
                // Rackett-corrected compressed liquid volume for better liquid density
                double vRackett = (1.0 / rf.RhoLiqRef) * Math.Pow(0.29056 - 0.08775 * rf.Omega,
                    Math.Pow(Math.Max(0.01, 1.0 - tr), 2.0 / 7.0) - Math.Pow(Math.Max(0.01, 1.0 - rf.TRef / rf.Tc), 2.0 / 7.0));
                v = vRackett;
            }
            double sq2 = Math.Sqrt(2.0);
            double logTerm = Math.Log(Math.Max(1e-12, (z + (1.0 + sq2) * B) / Math.Max(1e-12, z + (1.0 - sq2) * B)));
            double hDep = rf.R * T * (z - 1.0) + (T * daDt - a) / (2.0 * sq2 * b) * logTerm;
            double sDep = rf.R * Math.Log(Math.Max(1e-12, z - B)) + daDt / (2.0 * sq2 * b) * logTerm;

            // Compute reference offset at TRef, Psat(TRef) sat liquid so h_f(0°C) ~ HRefOffset
            double h = rf.HRefOffset + 200000.0 + hIg + hDep;
            double s = rf.SRefOffset + 730.0 + sIg - rf.R * Math.Log(pUse / 101325.0) + sDep;
            double u = h - pUse * v;
            double cp = Math.Max(rf.R * 1.1, cpIg + (pickLiquid ? 0.35 * cpIg : 0.08 * cpIg));
            double cv = Math.Max(rf.R * 0.5, cp - rf.R);
            double w = Math.Sqrt(Math.Max(100.0, (cp / cv) * rf.R * T * z));
            double mu = rf.MuGasRef * Math.Pow(T / 300.0, 0.75) * (pickLiquid ? 18.0 : 1.0);
            double kTh = rf.KGasRef * Math.Pow(T / 300.0, 0.8) * (pickLiquid ? 6.5 : 1.0);
            return new FluidState(T, pUse, v, h, u, s, cp, cv, pickLiquid ? -100.0 : 100.0, w, mu, kTh);
        }

        if (quality.HasValue)
        {
            double x = Math.Clamp(quality.Value, 0.0, 1.0);
            var l = EvalPhase(pSat, true);
            var v = EvalPhase(pSat, false);
            return new FluidState(
                T, pSat,
                l.V + x * (v.V - l.V),
                l.H + x * (v.H - l.H),
                l.U + x * (v.U - l.U),
                l.S + x * (v.S - l.S),
                l.Cp + x * (v.Cp - l.Cp),
                l.Cv + x * (v.Cv - l.Cv),
                x,
                l.SoundSpeed + x * (v.SoundSpeed - l.SoundSpeed),
                l.Viscosity + x * (v.Viscosity - l.Viscosity),
                l.Conductivity + x * (v.Conductivity - l.Conductivity));
        }

        return EvalPhase(P, isLiquid);
    }

    private static double IntegrateCp(RealFluidModel rf, double t0, double t1)
        => rf.Cp0 * (t1 - t0)
         + rf.Cp1 / 2.0 * (t1 * t1 - t0 * t0)
         + rf.Cp2 / 3.0 * (t1 * t1 * t1 - t0 * t0 * t0)
         + rf.Cp3 / 4.0 * (Math.Pow(t1, 4) - Math.Pow(t0, 4));

    private static double IntegrateCpOverT(RealFluidModel rf, double t0, double t1)
        => rf.Cp0 * Math.Log(t1 / t0)
         + rf.Cp1 * (t1 - t0)
         + rf.Cp2 / 2.0 * (t1 * t1 - t0 * t0)
         + rf.Cp3 / 3.0 * (t1 * t1 * t1 - t0 * t0 * t0);

    private static double SolveCubicPR(double A, double B, bool smallestRoot)
    {
        // Z^3 - (1 - B)Z^2 + (A - 3B^2 - 2B)Z - (AB - B^2 - B^3) = 0
        double c2 = -(1.0 - B);
        double c1 = A - 3.0 * B * B - 2.0 * B;
        double c0 = -(A * B - B * B - B * B * B);

        double p = c1 - c2 * c2 / 3.0;
        double q = 2.0 * c2 * c2 * c2 / 27.0 - c2 * c1 / 3.0 + c0;
        double disc = q * q / 4.0 + p * p * p / 27.0;

        var roots = new List<double>();
        if (disc > 0)
        {
            double s = Math.Sqrt(disc);
            double u = Math.Cbrt(-q / 2.0 + s);
            double v = Math.Cbrt(-q / 2.0 - s);
            roots.Add(u + v - c2 / 3.0);
        }
        else
        {
            double r = Math.Sqrt(Math.Max(1e-18, -p * p * p / 27.0));
            double phi = Math.Acos(Math.Clamp(-q / (2.0 * r), -1.0, 1.0));
            double m = 2.0 * Math.Cbrt(r);
            roots.Add(m * Math.Cos(phi / 3.0) - c2 / 3.0);
            roots.Add(m * Math.Cos((phi + 2.0 * Math.PI) / 3.0) - c2 / 3.0);
            roots.Add(m * Math.Cos((phi + 4.0 * Math.PI) / 3.0) - c2 / 3.0);
        }

        var valid = roots.Where(z => z > B * 1.0001).OrderBy(z => z).ToList();
        if (valid.Count == 0) return Math.Max(B * 1.05, 0.9);
        return smallestRoot ? valid[0] : valid[^1];
    }

    // =========================================================================
    // 3. Ideal Gases (NASA / Janaf Polynomials, SI: J/kg, J/(kg*K))
    // =========================================================================
    private sealed record IdealGasModel(
        double MolarMass, double Tc, double Pc,
        double A0, double A1, double A2, double A3, // Cp(T) = A0 + A1*T + A2*T^2 + A3*T^3 [J/(kg*K)]
        double H298, double S298, double Mu0, double SuthC, double K0);

    private static readonly Dictionary<string, IdealGasModel> IdealGases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AIR"] = new(28.97, 132.53, 3.786e6, 1048.4, -0.3837, 9.454e-4, -5.490e-7, 298615.0, 5695.0, 1.846e-5, 110.4, 0.0262),
        ["N2"] = new(28.0134, 126.19, 3.3958e6, 1072.0, -0.305, 7.65e-4, -3.55e-7, 309200.0, 6839.0, 1.781e-5, 111.0, 0.0258),
        ["O2"] = new(31.9988, 154.58, 5.043e6, 868.0, 0.095, 3.55e-4, -2.6e-7, 271400.0, 6411.0, 2.064e-5, 127.0, 0.0265),
        ["H2"] = new(2.01588, 33.145, 1.2964e6, 13960.0, 2.35, -0.0022, 1.1e-6, 4208000.0, 64790.0, 8.92e-6, 72.0, 0.1815),
        ["HE"] = new(4.0026, 5.195, 0.2275e6, 5193.2, 0, 0, 0, 1548300.0, 31510.0, 1.99e-5, 79.4, 0.1553),
        ["AR"] = new(39.948, 150.69, 4.863e6, 520.33, 0, 0, 0, 155136.0, 3876.0, 2.27e-5, 144.0, 0.0177),
        ["CH4"] = new(16.0425, 190.56, 4.599e6, 1200.0, 3.35, 6.2e-4, -4.8e-7, 622000.0, 11600.0, 1.11e-5, 169.0, 0.0341),
        ["CO"] = new(28.0101, 132.86, 3.494e6, 1086.0, -0.34, 8.2e-4, -3.7e-7, 309500.0, 7057.0, 1.78e-5, 118.0, 0.0250)
    };

    private static FluidState ComputeIdealGasState(string fluid, double T, double P)
    {
        var g = IdealGases[fluid];
        double R = 8314.462618 / g.MolarMass;
        double cp = g.A0 + g.A1 * T + g.A2 * T * T + g.A3 * T * T * T;
        double cv = cp - R;
        double t0 = 298.15;
        double h = g.H298
            + g.A0 * (T - t0)
            + g.A1 / 2.0 * (T * T - t0 * t0)
            + g.A2 / 3.0 * (T * T * T - t0 * t0 * t0)
            + g.A3 / 4.0 * (Math.Pow(T, 4) - Math.Pow(t0, 4));
        double u = h - R * T;
        double s = g.S298
            + g.A0 * Math.Log(T / t0)
            + g.A1 * (T - t0)
            + g.A2 / 2.0 * (T * T - t0 * t0)
            + g.A3 / 3.0 * (T * T * T - t0 * t0 * t0)
            - R * Math.Log(Math.Max(1.0, P) / 101325.0);
        double v = R * T / Math.Max(1.0, P);
        double gamma = cp / cv;
        double w = Math.Sqrt(gamma * R * T);
        double mu = g.Mu0 * Math.Pow(T / 300.0, 1.5) * (300.0 + g.SuthC) / (T + g.SuthC);
        double kTh = g.K0 * Math.Pow(T / 300.0, 0.85);
        return new FluidState(T, P, v, h, u, s, cp, cv, 100.0, w, mu, kTh);
    }

    // =========================================================================
    // 4. Psychrometrics (AirH2O — ASHRAE Hyland-Wexler / Magnus)
    // =========================================================================
    private static double EvaluatePsychrometrics(string prop, Dictionary<string, double> inputs, UnitSystemConfig units)
    {
        double P = inputs.TryGetValue("P", out double pIn) ? ToPa(pIn, units) : 101325.0;
        double T_K = inputs.TryGetValue("T", out double tIn) ? ToKelvin(tIn, units) : 298.15;
        double T_C = T_K - 273.15;

        double pws(double tc) => 610.94 * Math.Exp(17.625 * tc / (tc + 243.04));

        double w;
        if (inputs.TryGetValue("W", out double wIn))
        {
            w = wIn;
        }
        else if (inputs.TryGetValue("R", out double rIn))
        {
            double pv = rIn * pws(T_C);
            w = 0.621945 * pv / Math.Max(1.0, P - pv);
        }
        else if (inputs.TryGetValue("D", out double dIn))
        {
            double tdC = ToKelvin(dIn, units) - 273.15;
            double pv = pws(tdC);
            w = 0.621945 * pv / Math.Max(1.0, P - pv);
        }
        else if (inputs.TryGetValue("B", out double bIn))
        {
            double twbC = ToKelvin(bIn, units) - 273.15;
            double ws = 0.621945 * pws(twbC) / Math.Max(1.0, P - pws(twbC));
            w = ((2501.0 - 2.326 * twbC) * ws - 1.006 * (T_C - twbC)) / (2501.0 + 1.86 * T_C - 4.186 * twbC);
        }
        else
        {
            throw new ArgumentException("AirH2O requires P and two independent properties (e.g. T and R, W, D, or B).");
        }

        double pvAct = w * P / (0.621945 + w);
        double rh = Math.Clamp(pvAct / pws(T_C), 0.0, 1.0);
        double alpha = Math.Log(Math.Max(1e-6, pvAct / 610.94));
        double tdpC = 243.04 * alpha / (17.625 - alpha);
        double hJkg = (1.006 * T_C + w * (2501.0 + 1.86 * T_C)) * 1000.0;
        double vM3kg = 287.055 * T_K * (1.0 + 1.6078 * w) / P;

        // Wet-bulb via fast bisection
        double twbSolved = Bisect(-40.0, T_C + 0.01, twb =>
        {
            double ws = 0.621945 * pws(twb) / Math.Max(1.0, P - pws(twb));
            double wCalc = ((2501.0 - 2.326 * twb) * ws - 1.006 * (T_C - twb)) / (2501.0 + 1.86 * T_C - 4.186 * twb);
            return wCalc - w;
        });

        return prop switch
        {
            "HUMRAT" => w,
            "RELHUM" => rh,
            "DEWPOINT" => FromKelvin(tdpC + 273.15, units),
            "WETBULB" => FromKelvin(twbSolved + 273.15, units),
            "ENTHALPY" => FromJPerKg(hJkg, units),
            "VOLUME" => FromM3PerKg(vM3kg, units),
            "DENSITY" => FromKgPerM3((1.0 + w) / vM3kg, units),
            "TEMPERATURE" => FromKelvin(T_K, units),
            _ => throw new ArgumentException($"Unsupported AirH2O property '{prop}'.")
        };
    }

    // =========================================================================
    // 5. Solids & Incompressible Liquids
    // =========================================================================
    private sealed record SolidProps(double Rho, double Cp, double K, double Mu);

    private static readonly Dictionary<string, SolidProps> SolidData = new(StringComparer.OrdinalIgnoreCase)
    {
        ["COPPER"] = new(8933.0, 385.0, 401.0, 0),
        ["ALUMINUM"] = new(2702.0, 903.0, 237.0, 0),
        ["STEEL"] = new(7854.0, 434.0, 60.5, 0),
        ["STAINLESSSTEEL"] = new(7900.0, 477.0, 14.9, 0),
        ["IRON"] = new(7870.0, 447.0, 80.2, 0),
        ["SILICON"] = new(2330.0, 712.0, 148.0, 0),
        ["MERCURY"] = new(13529.0, 139.3, 8.54, 1.523e-3),
        ["ENGINEOIL"] = new(884.1, 1909.0, 0.145, 0.486)
    };

    private static double EvaluateSolid(string prop, SolidProps s, Dictionary<string, double> inputs, UnitSystemConfig units)
    {
        return prop switch
        {
            "DENSITY" => FromKgPerM3(s.Rho, units),
            "VOLUME" => FromM3PerKg(1.0 / s.Rho, units),
            "CP" or "CV" => FromJPerKgK(s.Cp, units),
            "CONDUCTIVITY" => s.K,
            "VISCOSITY" => s.Mu,
            "PRANDTL" => s.Mu > 0 ? s.Cp * s.Mu / s.K : 0,
            _ => throw new ArgumentException($"Property '{prop}' is not defined for solid/incompressible material.")
        };
    }

    // =========================================================================
    // Unit Conversion Helpers for Active $UnitSystem
    // =========================================================================
    private static double ToKelvin(double val, UnitSystemConfig u) => DimensionalUnits.ConvertTemperature(u.TemperatureUnit, "K", val);
    private static double FromKelvin(double k, UnitSystemConfig u) => DimensionalUnits.ConvertTemperature("K", u.TemperatureUnit, k);

    private static double ToPa(double val, UnitSystemConfig u) => val * DimensionalUnits.ConvertFactor(u.PressureUnit, "Pa");
    private static double FromPa(double pa, UnitSystemConfig u) => pa * DimensionalUnits.ConvertFactor("Pa", u.PressureUnit);

    private static double ToJPerKg(double val, UnitSystemConfig u)
        => u.IsSI ? val * DimensionalUnits.ConvertFactor(u.EnergyUnit, "J") : val * 2326.0;
    private static double FromJPerKg(double jkg, UnitSystemConfig u)
        => u.IsSI ? jkg * DimensionalUnits.ConvertFactor("J", u.EnergyUnit) : jkg / 2326.0;

    private static double ToJPerKgK(double val, UnitSystemConfig u)
        => u.IsSI ? val * DimensionalUnits.ConvertFactor(u.EnergyUnit, "J") : val * 4186.8;
    private static double FromJPerKgK(double jkgk, UnitSystemConfig u)
        => u.IsSI ? jkgk * DimensionalUnits.ConvertFactor("J", u.EnergyUnit) : jkgk / 4186.8;

    private static double ToM3PerKg(double val, UnitSystemConfig u) => u.IsSI ? val : val * 0.06242796;
    private static double FromM3PerKg(double v, UnitSystemConfig u) => u.IsSI ? v : v / 0.06242796;
    private static double ToKgPerM3(double val, UnitSystemConfig u) => u.IsSI ? val : val * 16.018463;
    private static double FromKgPerM3(double d, UnitSystemConfig u) => u.IsSI ? d : d / 16.018463;
}
