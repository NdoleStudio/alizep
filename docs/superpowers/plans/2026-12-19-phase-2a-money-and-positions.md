# Phase 2A: Money and Wallet Positions Implementation Plan

**Status:** The Phase 2 design was approved on 2026-12-19. This plan covers
the wallet calculator only; journal templates and persistence are separate slices.

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Calculate a wallet movement's exact native balance, carrying value and realised FX, including crossings between owned funds and debt.

**Architecture:** Put a pure, deterministic calculator in the existing API assembly. Callers supply an already valued economic movement; the calculator never reads the clock, selects a rate, calls Clerk or writes to PostgreSQL. Later posting and replay paths must use this same calculation.

**Tech Stack:** .NET 10, C# `decimal` at the boundary, `System.Numerics.BigInteger` for scaled intermediate arithmetic, existing xUnit v3/Microsoft.Testing.Platform tests.

**Spec:** [Phase 2 ledger and currency design, sections 3, 4 and 7](../specs/2026-12-19-phase-2-ledger-and-currency-design.md)

## Global Constraints

- Money is `numeric(22,2)` and rates are positive `numeric(24,12)`.
- Parse original decimal strings, never binary floating-point values. Round monetary results at the boundary, midpoint to even.
- "Every money-holding account allows unlimited negative balances." Numeric storage overflow is still an error.
- "Never divide by zero or blend positive assets and negative debt into one rate."
- Signed debits are positive and credits negative. `realisedFx = economicValue - bookChange`.
- No new package, database migration, public endpoint, generated-client edit, or live credential is needed for this slice.

---

## Files and scope

| Create                                        | Responsibility                                                                                        |
| --------------------------------------------- | ----------------------------------------------------------------------------------------------------- |
| `api\Api\Ledger\LedgerMath.cs`                | Strict wire parsing, scale/range checks and exact multiply/divide with one rounding step.             |
| `api\Api\Ledger\WalletPosition.cs`            | Immutable signed position and movement result; split owned/debt portions, return posting differences. |
| `api\Api.Tests\Ledger\LedgerMathTests.cs`     | Precision, invalid text, large products, overflow and midpoint cases.                                 |
| `api\Api.Tests\Ledger\WalletPositionTests.cs` | Independent reference amounts, conservation, full settlement, debt and deterministic replay.          |

Use `Api.Ledger` and `Api.Tests.Ledger`. Keep the calculator free of HTTP and persistence types. Input validation errors are `FormatException` for malformed decimal strings, `ArgumentOutOfRangeException` for invalid numeric/domain inputs, and `OverflowException` for an unrepresentable monetary result. No invalid input silently becomes zero.

Run commands from the standalone repository root with its pinned SDK. The local database is not needed for these focused tests.

### Task 1: Parse monetary inputs and value ratios exactly

**Files:** `api\Api\Ledger\LedgerMath.cs`, `api\Api.Tests\Ledger\LedgerMathTests.cs`.

**Interfaces:** `LedgerMath.ParseMoney(string)`, `ParseRate(string)`, `ConvertToBase(decimal amount, decimal rate)` and `Allocate(decimal total, decimal part, decimal whole)` return `decimal`. `Units(decimal)` returns a signed `BigInteger` count of hundredths and `Money(BigInteger)` converts a checked count back to a decimal. `Allocate` accepts nonnegative money with `0 <= part <= whole` and `whole > 0`.

- [ ] **1. Add boundary tests first.** Include the following independent expectations:

```csharp
[Theory]
[InlineData("1e2")]
[InlineData("1,200")]
[InlineData(" 1")]
[InlineData("1.001")]
[InlineData("1.")]
[InlineData("NaN")]
public void Rejects_non_wire_money(string input) =>
    Assert.Throws<FormatException>(() => LedgerMath.ParseMoney(input));

[Fact]
public void Rounds_once_even_when_the_intermediate_exceeds_decimal()
{
    Assert.Equal(7210.00m, LedgerMath.ParseMoney("7210.00"));
    Assert.Equal(0.000000000001m, LedgerMath.ParseRate("0.000000000001"));
    Assert.Equal(0.00m, LedgerMath.ConvertToBase(0.01m, 0.5m));
    Assert.Equal(0.02m, LedgerMath.ConvertToBase(0.03m, 0.5m));
    Assert.Equal(0.02m, LedgerMath.Allocate(0.05m, 1m, 2m));
    Assert.Equal(0.04m, LedgerMath.Allocate(0.07m, 1m, 2m));
    const decimal amount = 90000000000000000000m;
    Assert.Equal(amount / 2, LedgerMath.Allocate(amount, amount / 2, amount));
    Assert.Throws<OverflowException>(() => LedgerMath.ConvertToBase(amount, 2m));
}
```

- [ ] **2. Run the focused suite.** `dotnet test --project api\Api.Tests\Api.Tests.csproj -- --filter-class '*LedgerMathTests'`. Confirm the missing API, then run with a compiling minimal implementation to see a failing numerical assertion before implementing rounding.
- [ ] **3. Parse fixed-point strings.** Require ASCII digits, with an optional single decimal point followed by 1-2 or 1-12 digits. The wire inputs are unsigned magnitudes; event direction supplies the sign. Reject zero rates and an out-of-range value. Use `decimal.TryParse` with `NumberStyles.AllowDecimalPoint` and `CultureInfo.InvariantCulture` after lexical checks. Reject more than 20 integer digits for money or 12 for a rate; cap the input length before parsing. Check runtime decimals against those scale and range limits too.
- [ ] **4. Perform exact ratio rounding.** Use this private helper with nonnegative numerators and positive denominators:

```csharp
private static BigInteger RoundRatio(BigInteger numerator, BigInteger denominator)
{
    var quotient = BigInteger.DivRem(numerator, denominator, out var remainder);
    var difference = 2 * remainder - denominator;
    return difference > 0 || (difference == 0 && !quotient.IsEven)
        ? quotient + 1 : quotient;
}
```

Use `new BigInteger(amount * 100m)` after validation and scale a rate by `1000000000000m`. For conversion round `amountUnits * rateUnits / 10^12`; for allocation round `totalUnits * partUnits / wholeUnits`. Reject absolute results at or above `BigInteger.Pow(10, 22)` before casting to decimal and dividing by `100m`. Do not round an intermediate blended rate.

- [ ] **5. Confirm the focused tests pass**, including zero denominators, negative inputs, oversized amounts, excess precision and exact final allocation. Commit `feat(ledger): add exact money and rate arithmetic`.

### Task 2: Calculate signed wallet movements

**Files:** `api\Api\Ledger\WalletPosition.cs`, `api\Api.Tests\Ledger\WalletPositionTests.cs`.

**Consumes:** `LedgerMath.Units`, `Money` and `Allocate` from Task 1.

**Produces:** `WalletPosition(decimal Native, decimal Book)` with `Apply(decimal nativeDelta, decimal economicDelta)` returning `WalletMovement(WalletPosition After, decimal ClosingNative, decimal ClosingBook, decimal OpeningNative, decimal OpeningBook, decimal RealisedFx)`. Closing/opening fields are signed movements, not the balances after each part. A zero part produces no posting.

- [ ] **1. Write examples for both crossings before the calculator.**

```csharp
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
```

- [ ] **2. Run** `dotnet test --project api\Api.Tests\Api.Tests.csproj -- --filter-class '*WalletPositionTests'`. Establish a failing crossing case against the simple same-direction implementation.
- [ ] **3. Validate signed values and calculate the close.** Reject a zero movement, a nonzero book amount on a zero native balance, contradictory nonzero signs and invalid monetary precision. Permit a nonzero native movement with zero rounded economic value. In `Apply` use:

```csharp
var direction = Math.Sign(nativeDelta);
var quantity = Math.Abs(nativeDelta);
var closed = Math.Sign(Native) == -direction
    ? Math.Min(Math.Abs(Native), quantity) : 0m;
var closingBook = closed == 0m ? 0m
    : direction * LedgerMath.Allocate(Math.Abs(Book), closed, Math.Abs(Native));
var closingEconomic = direction * LedgerMath.Allocate(
    Math.Abs(economicDelta), closed, quantity);
```

- [ ] **4. Apply the remaining movement and check representable results.** `openingBook = economicDelta - closingEconomic` assigns any residue to the new side. The signed opening quantity is `nativeDelta - direction * closed`. Check each returned monetary value, including the final balances, against the storage range before returning. The FX difference is `closingEconomic - closingBook` because the opening portion enters at its economic value.
- [ ] **5. Run both classes** with `dotnet test --project api\Api.Tests\Api.Tests.csproj -- --filter-class '*LedgerMathTests' --filter-class '*WalletPositionTests'`. Commit `feat(ledger): split wallet assets and debt at zero`.

### Task 3: Verify replay and carrying-value conservation

**Files:** extend `api\Api.Tests\Ledger\WalletPositionTests.cs` and correct only calculator defects demonstrated by these cases.

**Consumes:** `WalletPosition.Apply` and `WalletMovement`. **Produces:** repeatable acceptance cases for journal and replay callers.

- [ ] **1. Add settlement and history tests.** A corrected economic quote must not alter the native movement:

```csharp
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
```

- [ ] **2. Exercise signed conservation.** For zero, positive, negative and partially depleted starts, test both directions and exact depletion. For each input require `After.Native == before.Native + nativeDelta`, `After.Book == before.Book + ClosingBook + OpeningBook`, `ClosingBook + OpeningBook + RealisedFx == economicDelta`. Include a base-currency case where native equals book and realised FX stays zero. Require range overflow to fail without mutating the prior position.
- [ ] **3. Verify the entire solution**, using `dotnet test --solution api\Api.slnx -c Release` with Docker running. Check `git diff --check` and that migrations, OpenAPI and the web client have not changed. Commit `test(ledger): cover wallet replay and settlement invariants`.

## Delivery boundary

This slice can be verified without networked Clerk authentication, database changes or a new public API. It does not complete Phase 2. The remaining slices are:

1. Tenant-scoped chart, account positions, ledger revisions and effective-dated rates.
2. Event templates, posting transactions, independent journal balance enforcement, receipts, audit, permissions and generated contracts.
3. Backdated corrections, preview/confirmation, dependency-aware replay, historical reads, real PostgreSQL race/rollback checks and workload measurements.

Each subsequent plan must use the reviewed calculator interface and the approved Phase 2 specification. Do not implement the Phase 3 background runner, reports or Phase 4 UI as part of the calculator.
