using Api.Ledger;

namespace Api.Tests.Ledger;

public sealed class LedgerMathTests
{
    [Theory]
    [InlineData("")]
    [InlineData("1e2")]
    [InlineData("1,200")]
    [InlineData(" 1")]
    [InlineData("1\n")]
    [InlineData("1\0")]
    [InlineData("1.001")]
    [InlineData("1.")]
    [InlineData(".1")]
    [InlineData("1.2.3")]
    [InlineData("-1")]
    [InlineData("+1")]
    [InlineData("NaN")]
    [InlineData("１２")]
    [InlineData("100000000000000000000")]
    public void Rejects_non_wire_money(string input) =>
        Assert.Throws<FormatException>(() => LedgerMath.ParseMoney(input));

    [Theory]
    [InlineData("1.0000000000001")]
    [InlineData("1000000000000")]
    [InlineData("-0.5")]
    [InlineData("1e-2")]
    public void Rejects_non_wire_rates(string input) =>
        Assert.Throws<FormatException>(() => LedgerMath.ParseRate(input));

    [Fact]
    public void Accepts_exact_currency_and_rate_boundaries()
    {
        Assert.Equal(0m, LedgerMath.ParseMoney("0"));
        Assert.Equal(7210m, LedgerMath.ParseMoney("7210.00"));
        Assert.Equal(0.1m, LedgerMath.ParseMoney("0.1"));
        Assert.Equal(99999999999999999999.99m, LedgerMath.ParseMoney("99999999999999999999.99"));
        Assert.Equal(0.000000000001m, LedgerMath.ParseRate("0.000000000001"));
        Assert.Equal(999999999999.999999999999m, LedgerMath.ParseRate("999999999999.999999999999"));
        Assert.Throws<ArgumentOutOfRangeException>(() => LedgerMath.ParseRate("0.00"));
    }

    [Fact]
    public void Rounds_midpoints_to_even_without_rounding_the_rate_first()
    {
        Assert.Equal(0m, LedgerMath.ConvertToBase(0.01m, 0.5m));
        Assert.Equal(0.02m, LedgerMath.ConvertToBase(0.03m, 0.5m));
        Assert.Equal(0.01m, LedgerMath.ConvertToBase(0.01m, 0.500000000001m));
        Assert.Equal(0.02m, LedgerMath.Allocate(0.05m, 1m, 2m));
        Assert.Equal(0.04m, LedgerMath.Allocate(0.07m, 1m, 2m));
    }

    [Fact]
    public void Large_intermediate_products_do_not_lose_hundredths()
    {
        const decimal amount = 90000000000000000000m;
        Assert.Equal(amount / 2, LedgerMath.Allocate(amount, amount / 2, amount));
        Assert.Equal(50000000000099999999.99m,
            LedgerMath.ConvertToBase(99999999999999999999.99m, 0.500000000001m));
        Assert.Throws<OverflowException>(() => LedgerMath.ConvertToBase(amount, 2m));
    }

    [Fact]
    public void Rejects_invalid_decimal_inputs_before_arithmetic()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => LedgerMath.ConvertToBase(-1m, 1m));
        Assert.Throws<ArgumentOutOfRangeException>(() => LedgerMath.ConvertToBase(0.001m, 1m));
        Assert.Throws<ArgumentOutOfRangeException>(() => LedgerMath.ConvertToBase(1m, 0m));
        Assert.Throws<ArgumentOutOfRangeException>(() => LedgerMath.ConvertToBase(1m, 0.0000000000001m));
        Assert.Throws<ArgumentOutOfRangeException>(() => LedgerMath.ConvertToBase(1m, 1000000000000m));
        Assert.Throws<ArgumentOutOfRangeException>(() => LedgerMath.Allocate(1m, 0m, 0m));
        Assert.Throws<ArgumentOutOfRangeException>(() => LedgerMath.Allocate(1m, 2m, 1m));
        Assert.Throws<ArgumentOutOfRangeException>(() => LedgerMath.Allocate(-1m, 1m, 1m));
        Assert.Throws<ArgumentOutOfRangeException>(() => LedgerMath.Allocate(1m, -1m, 1m));
    }
}
