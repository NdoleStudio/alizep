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
