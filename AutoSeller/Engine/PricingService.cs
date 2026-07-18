using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ArchiSteamFarm.Steam;

namespace AutoSeller;

/// <summary>Resolves a net sell price (cents) for an item under a chosen <see cref="PricingStrategy"/>, caching <c>priceoverview</c> responses to respect the 20/min rate limit.</summary>
internal sealed class PricingService {
	private readonly Bot Bot;

	/// <summary><c>priceoverview</c> responses cached by <c>market_hash_name</c>, with the UTC instant they were stored.</summary>
	private readonly ConcurrentDictionary<string, (ulong PriceCents, DateTime StoredAt)> PriceOverviewCache = new();

	private readonly ushort PriceCacheTtlMinutes;

	internal PricingService(Bot bot, ushort priceCacheTtlMinutes) {
		ArgumentNullException.ThrowIfNull(bot);
		Bot = bot;
		PriceCacheTtlMinutes = priceCacheTtlMinutes;
	}

	/// <summary>Resolves the net price (cents the seller receives) for <paramref name="marketHashName"/> under <paramref name="strategy"/>.</summary>
	/// <param name="appID">Market app ID (753 for Steam community items).</param>
	/// <param name="marketHashName">The item's <c>market_hash_name</c>.</param>
	/// <param name="strategy">Pricing strategy to apply.</param>
	/// <param name="undercutCents">For <see cref="PricingStrategy.UndercutLowest"/>: cents to subtract from the cheapest listing net.</param>
	/// <param name="fixedCents">For <see cref="PricingStrategy.Fixed"/>: the exact net price in cents.</param>
	/// <returns>The resolved net price in cents, or <see langword="null"/> when the market data needed to resolve the strategy is unavailable.</returns>
	internal async Task<ulong?> ResolvePrice(uint appID, string marketHashName, PricingStrategy strategy, ulong undercutCents, ulong fixedCents) {
		ArgumentException.ThrowIfNullOrEmpty(marketHashName);

		return strategy switch {
			PricingStrategy.UndercutLowest => await GetUndercutLowest(appID, marketHashName, undercutCents).ConfigureAwait(false),
			PricingStrategy.LowestListing => await GetCheapestListingNet(appID, marketHashName).ConfigureAwait(false),
			PricingStrategy.Fixed => fixedCents,
			PricingStrategy.HighestBuyOrder => await GetTopBuyOrder(marketHashName).ConfigureAwait(false),
			PricingStrategy.Median => await GetMedian(appID, marketHashName).ConfigureAwait(false),
			_ => null
		};
	}

	/// <summary>Net price of the cheapest active listing, minus <paramref name="undercutCents"/>. Never goes below 1 cent.</summary>
	private async Task<ulong?> GetUndercutLowest(uint appID, string marketHashName, ulong undercutCents) {
		ulong? cheapest = await GetCheapestListingNet(appID, marketHashName).ConfigureAwait(false);

		if (cheapest == null) {
			return null;
		}

		ulong undercut = cheapest.Value > undercutCents ? cheapest.Value - undercutCents : 1;

		return Math.Max(undercut, 1);
	}

	/// <summary>Net price of the cheapest active listing: <c>converted_price − converted_fee − converted_publisher_fee</c>.</summary>
	/// <remarks>Steam reports gross buyer price and the fees separately; the seller's net is the remainder. This avoids porting Steam's fee-rounding algorithm.</remarks>
	private async Task<ulong?> GetCheapestListingNet(uint appID, string marketHashName) {
		ListingsRenderResponse? render = await MarketRequest.GetRender(Bot, appID, marketHashName).ConfigureAwait(false);

		if (render?.ListingInfo == null || render.ListingInfo.Count == 0) {
			return null;
		}

		ulong? cheapest = null;

		foreach (ListingInfo listing in render.ListingInfo.Values) {
			// converted_price is the gross buyer amount; fees are what the platform and publisher take; net is the rest.
			// Skip malformed entries where fees would exceed the price to avoid a ulong underflow producing a bogus huge "cheapest".
			if (listing.ConvertedPrice < listing.ConvertedFee + listing.ConvertedPublisherFee) {
				continue;
			}

			ulong net = listing.ConvertedPrice - listing.ConvertedFee - listing.ConvertedPublisherFee;

			if (cheapest == null || net < cheapest.Value) {
				cheapest = net;
			}
		}

		return cheapest;
	}

	/// <summary>Highest active buy order price (cents). The buyer pays fees on top, so this is already the seller's net.</summary>
	private async Task<ulong?> GetTopBuyOrder(string marketHashName) {
		ItemOrdersHistogramResponse? histogram = await MarketRequest.GetItemOrdersHistogram(Bot, marketHashName).ConfigureAwait(false);

		// buy_order_graph entries are [priceCents, quantity, ...]; the first entry is the highest-priced buy order.
		if (histogram?.BuyOrderGraph == null || histogram.BuyOrderGraph.Count == 0 || histogram.BuyOrderGraph[0].Count == 0) {
			return null;
		}

		decimal top = histogram.BuyOrderGraph[0][0];
		decimal rounded = Math.Round(top, MidpointRounding.AwayFromZero);

		// Reject non-positive and out-of-ulong values (a malformed histogram must never overflow the cast or yield a 0-cent listing).
		if (rounded <= 0 || rounded > ulong.MaxValue) {
			return null;
		}

		return (ulong) rounded;
	}

	/// <summary>24h median price from <c>priceoverview</c>, parsed from the currency-formatted string and cached per <see cref="PriceCacheTtlMinutes"/>.</summary>
	private async Task<ulong?> GetMedian(uint appID, string marketHashName) {
		if (PriceOverviewCache.TryGetValue(marketHashName, out (ulong PriceCents, DateTime StoredAt) cached) && IsFresh(cached.StoredAt)) {
			return cached.PriceCents;
		}

		PriceOverviewResponse? overview = await MarketRequest.GetPriceOverview(Bot, appID, marketHashName).ConfigureAwait(false);

		if (overview?.Success != true || string.IsNullOrEmpty(overview.MedianPrice)) {
			return null;
		}

		ulong? cents = ParsePriceString(overview.MedianPrice);

		if (cents == null) {
			return null;
		}

		PriceOverviewCache[marketHashName] = (cents.Value, DateTime.UtcNow);

		return cents;
	}

	/// <summary><see langword="true"/> while a cached entry is still within its TTL. <see cref="PriceCacheTtlMinutes"/> of <c>0</c> means "never fresh" (no caching, always refetch).</summary>
	private bool IsFresh(DateTime storedAt) => PriceCacheTtlMinutes != 0 && DateTime.UtcNow - storedAt < TimeSpan.FromMinutes(PriceCacheTtlMinutes);

	/// <summary>Parses a Steam currency-formatted price string (e.g. "<c>Starting at: $0.05</c>", "<c>0,05€</c>") into cents.</summary>
	private static ulong? ParsePriceString(string price) {
		// Keep only digits and the decimal separators; strip currency symbols, "Starting at:", thousands separators.
		string cleaned = new string(price.Where(static c => char.IsDigit(c) || c == '.' || c == ',').ToArray());

		// A trailing separator with no digit after it (e.g. the "." in RUB "1.234,56 руб.") is never a decimal
		// indicator — it comes from the currency tag. Trim it so it cannot become the chosen decimal separator.
		cleaned = cleaned.TrimEnd('.', ',');

		if (string.IsNullOrEmpty(cleaned)) {
			return null;
		}

		// Steam uses either '.' or ',' as the decimal separator depending on currency. Treat the last separator as decimal.
		int lastDot = cleaned.LastIndexOf('.');
		int lastComma = cleaned.LastIndexOf(',');

		char decimalSeparator = lastComma > lastDot ? ',' : '.';

		string[] parts = cleaned.Split(decimalSeparator);

		if (parts.Length == 0) {
			return null;
		}

		// Rejoin integer-part thousands separators, if any, then parse.
		// The whole part may still contain the non-decimal separator as a thousands grouping ("1,234" or "1.234"), so strip every non-digit before parsing.
		string wholeDigits = new string(parts[0].Where(static c => char.IsDigit(c)).ToArray());

		if (wholeDigits.Length == 0 || !ulong.TryParse(wholeDigits, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong whole)) {
			return null;
		}

		ulong cents = whole * 100;

		if (parts.Length > 1 && parts[1].Length > 0) {
			// Take at most two fractional digits.
			string fraction = parts[1].Length > 2 ? parts[1][..2] : parts[1].PadRight(2, '0');

			if (!ulong.TryParse(fraction, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong fractionalCents)) {
				return null;
			}

			cents += parts[1].Length == 1 ? fractionalCents * 10 : fractionalCents;
		}

		return cents;
	}
}