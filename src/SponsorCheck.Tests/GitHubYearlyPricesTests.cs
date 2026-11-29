public class GitHubYearlyPricesTests
{
    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments("  ")]
    [Arguments(";")]
    public async Task Unset_IsTheEmptyList(string? raw)
    {
        await Assert.That(GitHubYearlyPrices.TryParse(raw, out var prices, out _)).IsTrue();
        await Assert.That(prices.IsEmpty).IsTrue();
        await Assert.That(prices.ToString()).IsEqualTo("");
    }

    [Test]
    public async Task Parses_SortsAndDedupes()
    {
        await Assert.That(GitHubYearlyPrices.TryParse(" 1200; 60;240 ;360;60;", out var prices, out _)).IsTrue();
        await Assert.That(prices.Dollars).IsEquivalentTo([60, 240, 360, 1200]);
        // The canonical form is what the shared fetch is keyed on.
        await Assert.That(prices.ToString()).IsEqualTo("60;240;360;1200");
    }

    [Test]
    [Arguments("1,200", "1,200")]
    [Arguments("60;$240", "$240")]
    [Arguments("60.00", "60.00")]
    [Arguments("+60", "+60")]
    [Arguments("0", "0")]
    [Arguments("-60", "-60")]
    [Arguments("sixty", "sixty")]
    [Arguments("60 240", "60 240")]
    public async Task Invalid_NamesTheBadPrice(string raw, string expected)
    {
        // "1,200" is why the separator is ';': with ',' it would have read as $1 and $200.
        await Assert.That(GitHubYearlyPrices.TryParse(raw, out var prices, out var invalid)).IsFalse();
        await Assert.That(invalid).IsEqualTo(expected);
        await Assert.That(prices.IsEmpty).IsTrue();
    }

    [Test]
    public async Task Contains_MatchesAnAmountInCents()
    {
        GitHubYearlyPrices.TryParse("60;1200", out var prices, out _);
        await Assert.That(prices.Contains(6000)).IsTrue();
        await Assert.That(prices.Contains(120000)).IsTrue();
        await Assert.That(prices.Contains(500)).IsFalse();
        // Prices are whole dollars, so an amount with cents is on no list.
        await Assert.That(prices.Contains(6001)).IsFalse();
        await Assert.That(prices.Contains(0)).IsFalse();
        await Assert.That(GitHubYearlyPrices.None.Contains(6000)).IsFalse();
    }
}
