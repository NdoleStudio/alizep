using System.Globalization;
using System.Numerics;

namespace Api.Ledger;

public static class LedgerMath
{
    private const long RateScale = 1_000_000_000_000L;
    private const decimal MoneyLimit = 100_000_000_000_000_000_000m;
    private static readonly BigInteger UnitsLimit = BigInteger.Pow(10, 22);

    public static decimal ParseMoney(string input) => ParseMagnitude(input, 20, 2);

    public static decimal ParseRate(string input)
    {
        var rate = ParseMagnitude(input, 12, 12);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rate);
        return rate;
    }

    public static BigInteger Units(decimal amount)
    {
        if (amount.Scale > 2 || Math.Abs(amount) >= MoneyLimit)
            throw new ArgumentOutOfRangeException(nameof(amount), "Expected numeric(22,2) money.");
        return new BigInteger(amount * 100m);
    }

    public static decimal Money(BigInteger units)
    {
        if (BigInteger.Abs(units) >= UnitsLimit)
            throw new OverflowException("The monetary result exceeds numeric(22,2).");
        return (decimal)units / 100m;
    }

    public static decimal ConvertToBase(decimal amount, decimal rate)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(amount);
        if (rate <= 0m || rate >= RateScale || rate.Scale > 12)
            throw new ArgumentOutOfRangeException(nameof(rate), "Expected a positive numeric(24,12) rate.");
        return Money(RoundRatio(Units(amount) * new BigInteger(rate * RateScale), RateScale));
    }

    public static decimal Allocate(decimal total, decimal part, decimal whole)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(total);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(whole);
        ArgumentOutOfRangeException.ThrowIfNegative(part);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(part, whole);
        return ConvertByConsideration(total, part, whole);
    }

    internal static decimal ConvertByConsideration(decimal total, decimal part, decimal whole)
    {
        return Money(RoundRatio(Units(total) * Units(part), Units(whole)));
    }

    private static BigInteger RoundRatio(BigInteger numerator, BigInteger denominator)
    {
        var quotient = BigInteger.DivRem(numerator, denominator, out var remainder);
        var difference = 2 * remainder - denominator;
        return difference > 0 || (difference == 0 && !quotient.IsEven) ? quotient + 1 : quotient;
    }

    private static decimal ParseMagnitude(string input, int integerDigits, int scale)
    {
        if (string.IsNullOrEmpty(input) || input.Length > integerDigits + scale + 1)
            throw new FormatException("Expected an unsigned fixed-point amount.");
        var separator = input.IndexOf('.');
        var whole = separator < 0 ? input.AsSpan() : input.AsSpan(0, separator);
        var fraction = separator < 0 ? ReadOnlySpan<char>.Empty : input.AsSpan(separator + 1);
        if (whole.IsEmpty || whole.Length > integerDigits || whole.ContainsAnyExceptInRange('0', '9')
            || (separator >= 0 && fraction.IsEmpty) || fraction.Length > scale
            || fraction.ContainsAnyExceptInRange('0', '9')
            || !decimal.TryParse(input, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
            throw new FormatException("Expected an unsigned fixed-point amount within the allowed precision.");
        return value;
    }
}
