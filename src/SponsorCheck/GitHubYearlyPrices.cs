// The one-time GitHub Sponsors payments an author has declared to buy a year of sponsorship, from
// the GitHubSponsorsYearlyPrices metadatum on the SponsorCheck reference: whole dollars, separated
// by ';', e.g. "60;240;360;1200".
//
// GitHub Sponsors has no yearly tier, so a year paid up front arrives as a one-time payment, and
// nothing in the payment says what it was for: $1,200 is a year at $100 a month or twenty years at
// $5. SponsorCheck does not guess. A one-time payment counts for a year only when its amount is on
// this list, and for one month otherwise.
//
// ';' rather than ',' is what keeps a typo from passing: "1,200" fails to parse as a price, where
// a comma separator would quietly read it as $1 and $200.
public sealed class GitHubYearlyPrices
{
    public const string AuthorMetadataName = "GitHubSponsorsYearlyPrices";

    // Ascending and without duplicates, so equal lists compare and print alike however the author
    // ordered them.
    readonly int[] dollars;

    GitHubYearlyPrices(int[] dollars) =>
        this.dollars = dollars;

    public static GitHubYearlyPrices None { get; } = new([]);

    public IReadOnlyList<int> Dollars => dollars;

    public bool IsEmpty => dollars.Length == 0;

    // GitHub reports an amount in cents. Prices are whole dollars, so an amount with cents is on no
    // list.
    public bool Contains(int amountInCents) =>
        amountInCents > 0 &&
        amountInCents % 100 == 0 &&
        Array.BinarySearch(dollars, amountInCents / 100) >= 0;

    // NumberStyles.None per price, the rule PrivateSponsorMaxTermMonths and MaxTermMonths use, so
    // "$60", "+60", "60.00" and "1,200" are rejected rather than reinterpreted. Empty entries are
    // skipped, so a trailing ';' is harmless. Unset is the empty list: every one-time payment counts
    // for one month, as it did before the setting existed.
    public static bool TryParse(string? raw, out GitHubYearlyPrices prices, out string? invalid)
    {
        prices = None;
        invalid = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        var parsed = new SortedSet<int>();
        foreach (var part in raw!.Split(';'))
        {
            var price = part.Trim();
            if (price.Length == 0)
            {
                continue;
            }

            if (!int.TryParse(price, NumberStyles.None, CultureInfo.InvariantCulture, out var amount) ||
                amount < 1)
            {
                invalid = price;
                return false;
            }

            parsed.Add(amount);
        }

        prices = parsed.Count == 0 ? None : new([.. parsed]);
        return true;
    }

    // The canonical form. The shared fetch is keyed on it, so "1200;60" and "60; 1200" share one.
    public override string ToString() =>
        string.Join(";", dollars.Select(_ => _.ToString(CultureInfo.InvariantCulture)));
}
