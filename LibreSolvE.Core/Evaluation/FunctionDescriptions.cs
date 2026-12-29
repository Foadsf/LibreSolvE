namespace LibreSolvE.Core.Evaluation;

/// <summary>What the built-in functions give, for Function Info and the Help Index.</summary>
internal static class FunctionDescriptions
{
    private const string Angles = " The angle is in degrees or radians, as the unit system says.";
    private static readonly Dictionary<string, string> Texts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SIN"] = "Sine." + Angles, ["COS"] = "Cosine." + Angles, ["TAN"] = "Tangent." + Angles, ["SEC"] = "Secant, 1/cos(x)." + Angles, ["CSC"] = "Cosecant, 1/sin(x)." + Angles, ["COT"] = "Cotangent, 1/tan(x)." + Angles,
        ["ASIN"] = "Arcsine." + Angles, ["ARCSIN"] = "Arcsine." + Angles, ["ACOS"] = "Arccosine." + Angles, ["ARCCOS"] = "Arccosine." + Angles, ["ATAN"] = "Arctangent." + Angles, ["ARCTAN"] = "Arctangent." + Angles,
        ["ATAN2"] = "Arctangent of y/x in the right quadrant." + Angles, ["ARCTAN2"] = "Arctangent of y/x in the right quadrant." + Angles,
        ["SIND"] = "Sine of an angle in degrees.", ["COSD"] = "Cosine of an angle in degrees.", ["TAND"] = "Tangent of an angle in degrees.",
        ["SINH"] = "Hyperbolic sine.", ["COSH"] = "Hyperbolic cosine.", ["TANH"] = "Hyperbolic tangent.",
        ["ASINH"] = "Inverse hyperbolic sine.", ["ARCSINH"] = "Inverse hyperbolic sine.", ["ACOSH"] = "Inverse hyperbolic cosine, for x of 1 or more.", ["ARCCOSH"] = "Inverse hyperbolic cosine, for x of 1 or more.",
        ["ATANH"] = "Inverse hyperbolic tangent, for x between -1 and 1.", ["ARCTANH"] = "Inverse hyperbolic tangent, for x between -1 and 1.",
        ["EXP"] = "e to the power x.", ["LN"] = "Natural logarithm, for x above 0.", ["LOG"] = "Natural logarithm, the same as LN. For base 10 use LOG10.", ["LOG10"] = "Logarithm to base 10.", ["LOG2"] = "Logarithm to base 2.",
        ["SQRT"] = "Square root.", ["CBRT"] = "Cube root, also of negative numbers.", ["POW"] = "base to the power exp, the same as base^exp.", ["ABS"] = "The number without its sign.", ["SIGN"] = "-1, 0 or 1: the sign of x.",
        ["SQUAREWAVE"] = "A square wave: value1 in the first half of each period, value2 in the second.", ["MOD"] = "What is left when x is divided by y.",
        ["CEIL"] = "The next whole number up.", ["FLOOR"] = "The next whole number down.", ["ROUND"] = "The nearest whole number, or with so many digits after the point.", ["TRUNC"] = "The whole part of x.",
        ["RANDOM"] = "A random number between low and high, the same chance for each.", ["RANDG"] = "A random number from a normal distribution with this mean and standard deviation.",
        ["RealCubicRoot"] = "The first real root of a cubic polynomial with these coefficients.",
        ["ERF"] = "Error function.", ["ERFC"] = "Complementary error function, 1 - erf(x).", ["GAMMA"] = "Gamma function.", ["GAMMA_"] = "Gamma function.", ["GAMMALN"] = "Natural logarithm of the gamma function.", ["FACTORIAL"] = "1*2*3*...*n.",
        ["CHI_SQUARE"] = "Chi-square distribution with k degrees of freedom.", ["PROBABILITY"] = "The chance that a value from a normal distribution with mean mu and standard deviation sigma lies between x1 and x2.",
        ["BESSELJ"] = "Bessel function of the first kind of order n.", ["BESSELY"] = "Bessel function of the second kind of order n.", ["BESSELI"] = "Modified Bessel function of the first kind of order n.", ["BESSELK"] = "Modified Bessel function of the second kind of order n.",
        ["BESSEL_J0"] = "Bessel function of the first kind of order 0.", ["BESSEL_J1"] = "Bessel function of the first kind of order 1.", ["BESSEL_Y0"] = "Bessel function of the second kind of order 0.", ["BESSEL_Y1"] = "Bessel function of the second kind of order 1.",
        ["BESSEL_I0"] = "Modified Bessel function of the first kind of order 0.", ["BESSEL_I1"] = "Modified Bessel function of the first kind of order 1.", ["BESSEL_K0"] = "Modified Bessel function of the second kind of order 0.", ["BESSEL_K1"] = "Modified Bessel function of the second kind of order 1.",
        ["Ber"] = "Kelvin function ber.", ["Bei"] = "Kelvin function bei.", ["Debye"] = "Debye function, for the specific heat of solids at low temperature.",
        ["STEP"] = "1 when x is 0 or more, otherwise 0.", ["IF"] = "X when A < B, Y when A = B, Z when A > B. With three arguments: one of two values by a condition.",
        ["MIN"] = "The smallest of the values.", ["MAX"] = "The largest of the values.", ["AVERAGE"] = "The mean of the values, such as Average(X[1..5]).", ["STDDEV"] = "The standard deviation of the values.",
        ["SUM"] = "The sum of the values, such as Sum(X[1..5]) or Sum(X[i]^2, i=1, 5).", ["PRODUCT"] = "The product of the values, such as Product(X[1..5]) or Product(X[i], i=1, 5).",
        ["CIS"] = "cos(angle) + i*sin(angle).", ["REAL"] = "The real part of a complex number.", ["IMAG"] = "The imaginary part of a complex number.", ["CONJ"] = "The complex conjugate.", ["MAGNITUDE"] = "The magnitude of a complex number.",
        ["ANGLE"] = "The angle of a complex number, in the angle unit of the model.", ["ANGLERAD"] = "The angle of a complex number in radians.", ["ANGLEDEG"] = "The angle of a complex number in degrees.",
        ["Cmplx_Mag"] = "The magnitude of re + i*im.", ["Cmplx_Angle"] = "The angle of re + i*im.", ["Cmplx_Real"] = "The real part of a number given by magnitude and angle.", ["Cmplx_Imag"] = "The imaginary part of a number given by magnitude and angle.",
        ["Cmplx_MulRe"] = "The real part of (a + ib)(c + id).", ["Cmplx_MulIm"] = "The imaginary part of (a + ib)(c + id).", ["Cmplx_DivRe"] = "The real part of (a + ib)/(c + id).", ["Cmplx_DivIm"] = "The imaginary part of (a + ib)/(c + id).",
        ["RGB"] = "A colour from red, green and blue between 0 and 255, for the Diagram window.",
        ["CONVERT"] = "The factor between two units: x_m = x_ft*Convert(ft, m).", ["CONVERTTEMP"] = "A temperature on another scale: ConvertTemp(C, F, 100) is 212.", ["UNITSYSTEM"] = "1 when the model uses this unit or system, otherwise 0: UnitSystem('SI').",
        ["INTEGRAL"] = "The integral of an expression, or the solution of a differential equation: y = y_0 + Integral(dydt, t, 0, 10). Without a step the steps adapt themselves.", ["INTEGRALVALUE"] = "The value that a variable of the $IntegralTable had at time t."
    };

    public static string Of(string name) => Texts.GetValueOrDefault(name, "");
}
