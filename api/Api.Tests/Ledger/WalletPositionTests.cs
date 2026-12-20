using Api.Ledger;

namespace Api.Tests.Ledger;

public sealed class WalletPositionTests
{
    [Fact]
    public void Spending_then_repaying_splits_each_crossing_at_zero()
    {
        var spend = new WalletPosition(100m, 50m).Apply(-150m, -90m);
        Assert.Equal(new WalletPosition(-50m, -30m), spend.After);
        Assert.Equal((-100m, -50m), (spend.ClosingNative, spend.ClosingBook));
        Assert.Equal((-50m, -30m), (spend.OpeningNative, spend.OpeningBook));
        Assert.Equal(-10m, spend.RealisedFx);

        var repay = spend.After.Apply(80m, 56m);
        Assert.Equal(new WalletPosition(30m, 21m), repay.After);
        Assert.Equal((50m, 30m), (repay.ClosingNative, repay.ClosingBook));
        Assert.Equal((30m, 21m), (repay.OpeningNative, repay.OpeningBook));
        Assert.Equal(5m, repay.RealisedFx);
    }

    [Fact]
    public void Blended_cost_is_not_the_transaction_rate()
    {
        var first = new WalletPosition(0m, 0m).Apply(1000m, 500m);
        var second = first.After.Apply(500m, 300m);
        var spent = second.After.Apply(-300m, -180m);
        Assert.Equal(new WalletPosition(1200m, 640m), spent.After);
        Assert.Equal(-20m, spent.RealisedFx);
    }

    [Fact]
    public void Partial_repayment_uses_blended_debt_cost()
    {
        var debt = new WalletPosition(-1000m, -500m).Apply(-500m, -300m).After;
        var payment = debt.Apply(300m, 180m);
        Assert.Equal(new WalletPosition(-1200m, -640m), payment.After);
        Assert.Equal(160m, payment.ClosingBook);
        Assert.Equal(20m, payment.RealisedFx);
    }

    [Fact]
    public void A_corrected_spend_quote_changes_fx_not_owned_units()
    {
        var prior = new WalletPosition(656m, 328m);
        var original = prior.Apply(-200m, -100m);
        var corrected = prior.Apply(-200m, -120m);
        Assert.Equal(new WalletPosition(456m, 228m), original.After);
        Assert.Equal(original.After, corrected.After);
        Assert.Equal(0m, original.RealisedFx);
        Assert.Equal(-20m, corrected.RealisedFx);
        Assert.Equal(corrected, prior.Apply(-200m, -120m));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void Last_settlement_consumes_the_residual_book_value(int sign)
    {
        var start = new WalletPosition(sign * 3m, sign * 0.01m);
        var first = start.Apply(-sign * 1m, 0m);
        Assert.Equal(sign * 0.01m, first.After.Book);
        var last = first.After.Apply(-sign * 2m, -sign * 0.01m);
        Assert.Equal(new WalletPosition(0m, 0m), last.After);
    }

    [Fact]
    public void Rounding_at_a_crossing_assigns_the_remainder_to_the_new_pool()
    {
        var result = new WalletPosition(-1m, -0.03m).Apply(2m, 0.05m);
        Assert.Equal(-0.01m, result.RealisedFx);
        Assert.Equal(new WalletPosition(1m, 0.03m), result.After);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void Base_currency_crossings_never_recognise_fx(int sign)
    {
        var before = new WalletPosition(sign * 100m, sign * 100m);
        var movement = before.Apply(-sign * 150m, -sign * 150m);
        Assert.Equal(new WalletPosition(-sign * 50m, -sign * 50m), movement.After);
        Assert.Equal(0m, movement.RealisedFx);
    }

    [Fact]
    public void Each_movement_conserves_quantity_and_signed_value_across_both_sides_of_zero()
    {
        var before = new WalletPosition(0m, 0m);
        foreach (var (quantity, value) in new (decimal, decimal)[]
        {
            (5m, 2.01m), (-2m, -1.01m), (3m, 1.25m), (-6m, -2.71m),
            (-8m, -5.12m), (3m, 2.01m), (-2m, -1.45m), (10m, 8.03m), (-6m, -4.81m)
        })
        {
            var movement = before.Apply(quantity, value);
            Assert.Equal(quantity, movement.ClosingNative + movement.OpeningNative);
            Assert.Equal(before.Native + quantity, movement.After.Native);
            Assert.Equal(before.Book + movement.ClosingBook + movement.OpeningBook, movement.After.Book);
            Assert.Equal(value, movement.ClosingBook + movement.OpeningBook + movement.RealisedFx);
            before = movement.After;
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void Rejects_native_or_book_overflow_without_changing_the_prior_position(int sign)
    {
        const decimal limit = 99999999999999999999.99m;
        var nativeLimit = new WalletPosition(sign * limit, sign * 1m);
        var bookLimit = new WalletPosition(sign * 1m, sign * limit);
        Assert.Throws<OverflowException>(() => nativeLimit.Apply(sign * 0.01m, sign * 0.01m));
        Assert.Throws<OverflowException>(() => bookLimit.Apply(sign * 0.01m, sign * 0.01m));
        Assert.Equal(sign * limit, nativeLimit.Native);
        Assert.Equal(sign * limit, bookLimit.Book);
    }

    [Fact]
    public void Rejects_impossible_positions_and_invalid_movements()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WalletPosition(0m, 1m));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WalletPosition(-1m, 1m));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WalletPosition(1m, -1m));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WalletPosition(1.001m, 1m));
        var prior = new WalletPosition(5m, 2m);
        Assert.Throws<ArgumentOutOfRangeException>(() => prior.Apply(0m, 0m));
        Assert.Throws<ArgumentOutOfRangeException>(() => prior.Apply(1m, -1m));
        Assert.Throws<ArgumentOutOfRangeException>(() => prior.Apply(-1m, 1m));
        Assert.Throws<ArgumentOutOfRangeException>(() => prior.Apply(0.001m, 1m));
        Assert.Throws<ArgumentOutOfRangeException>(() => prior.Apply(1m, 0.001m));
    }
}
