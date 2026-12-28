namespace LibreSolvE.Core.Properties;

/// <summary>Radiation view factors with an exact formula, from Howell's catalogue, with the arguments of EES's View Factors library.</summary>
public static class ViewFactors
{
    /// <summary>F3D_1(a, b, c): Identical parallel directly opposed rectangles a x b separated by c.</summary>
    public static double F3D_1(double a, double b, double c)
    {
        if (a <= 0 || b <= 0 || c <= 0) return 0.0;
        double X = a / c, Y = b / c;
        double x2 = X * X, y2 = Y * Y;
        double sqX = Math.Sqrt(1.0 + x2), sqY = Math.Sqrt(1.0 + y2);
        double term1 = Math.Log(Math.Sqrt((1.0 + x2) * (1.0 + y2) / (1.0 + x2 + y2)));
        double term2 = X * sqY * Math.Atan(X / sqY);
        double term3 = Y * sqX * Math.Atan(Y / sqX);
        double term4 = -X * Math.Atan(X) - Y * Math.Atan(Y);
        return Math.Clamp((2.0 / (Math.PI * X * Y)) * (term1 + term2 + term3 + term4), 0.0, 1.0);
    }

    /// <summary>F3D_2(a, b, c) as in EES: from rectangle 1 of height a to the perpendicular rectangle 2 of height b, with a common edge of length c.</summary>
    public static double F3D_2(double a, double b, double c)
    {
        if (a <= 0 || b <= 0 || c <= 0) return 0.0;
        double H = b / c, W = a / c;
        double h2 = H * H, w2 = W * W, s2 = h2 + w2;
        double t1 = W * Math.Atan(1.0 / W) + H * Math.Atan(1.0 / H) - Math.Sqrt(s2) * Math.Atan(1.0 / Math.Sqrt(s2));
        double lnArg = ((1.0 + w2) * (1.0 + h2) / (1.0 + s2))
                     * Math.Pow(w2 * (1.0 + s2) / ((1.0 + w2) * s2), w2)
                     * Math.Pow(h2 * (1.0 + s2) / ((1.0 + h2) * s2), h2);
        double t2 = 0.25 * Math.Log(Math.Max(1e-30, lnArg));
        return Math.Clamp((1.0 / (Math.PI * W)) * (t1 + t2), 0.0, 1.0);
    }

    /// <summary>F3D_3(r1, r2, h): Parallel coaxial circular disks of radii r1, r2 separated by h.</summary>
    public static double F3D_3(double r1, double r2, double h)
    {
        if (r1 <= 0 || r2 <= 0 || h <= 0) return 0.0;
        double R1 = r1 / h, R2 = r2 / h;
        double X = 1.0 + (1.0 + R2 * R2) / (R1 * R1);
        double rad = Math.Sqrt(Math.Max(0.0, X * X - 4.0 * (R2 / R1) * (R2 / R1)));
        return Math.Clamp(0.5 * (X - rad), 0.0, 1.0);
    }

    /// <summary>F3D_4(r_1, r_2, w) as in EES: from the inner of two coaxial cylinders of length w to the outer one.</summary>
    public static double F3D_4(double r1, double r2, double h)
    {
        if (r1 <= 0 || r2 <= r1 || h <= 0) return 0.0;
        double R = r2 / r1, L = h / r1;
        double A = L * L + R * R - 1.0;
        double B = L * L - R * R + 1.0;
        double t1 = (1.0 / R) - (1.0 / (Math.PI * R)) * (
            Math.Acos(Math.Clamp(B / A, -1.0, 1.0))
            - (1.0 / (2.0 * L)) * (
                Math.Sqrt(Math.Max(0.0, (A + 2.0) * (A + 2.0) - 4.0 * R * R)) * Math.Acos(Math.Clamp(B / (R * A), -1.0, 1.0))
                + B * Math.Asin(Math.Clamp(1.0 / R, -1.0, 1.0))
                - Math.PI * A / 2.0));
        return Math.Clamp(R * t1, 0.0, 1.0);
    }
}
