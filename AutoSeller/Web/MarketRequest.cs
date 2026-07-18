using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using ArchiSteamFarm.Steam;
using ArchiSteamFarm.Steam.Data;
using ArchiSteamFarm.Web;
using ArchiSteamFarm.Web.Responses;

namespace AutoSeller;

/// <summary>Steam Community Market web requests, all routed through a bot's <see cref="Bot.ArchiWebHandler"/> so ASF's rate limiter and session apply.</summary>
internal static class MarketRequest {
	/// <summary>Creates a sell listing for one asset.</summary>
	/// <param name="bot">The bot whose inventory is being sold.</param>
	/// <param name="asset">The asset to list (from <c>GetInventory</c>).</param>
	/// <param name="amount">Quantity to list (1 unless the asset is stackable).</param>
	/// <param name="priceCents">Net price the seller receives, in cents. Fees are added on top for the buyer.</param>
	/// <returns>The parsed Steam response, or <see langword="null"/> when the request failed.</returns>
	internal static async Task<SellItemResponse?> SellItem(Bot bot, Asset asset, uint amount, ulong priceCents) {
		ArgumentNullException.ThrowIfNull(bot);
		ArgumentNullException.ThrowIfNull(asset);

		Uri request = new(ArchiSteamFarm.Steam.Integration.ArchiWebHandler.SteamCommunityURL, "/market/sellitem/");
		Uri referer = new(ArchiSteamFarm.Steam.Integration.ArchiWebHandler.SteamCommunityURL, $"/profiles/{bot.SteamID}/inventory");

		Dictionary<string, string> data = new(5, StringComparer.Ordinal) {
			{ "appid", asset.AppID.ToString(CultureInfo.InvariantCulture) },
			{ "contextid", asset.ContextID.ToString(CultureInfo.InvariantCulture) },
			{ "assetid", asset.AssetID.ToString(CultureInfo.InvariantCulture) },
			{ "amount", amount.ToString(CultureInfo.InvariantCulture) },
			{ "price", priceCents.ToString(CultureInfo.InvariantCulture) }
		};

		ObjectResponse<SellItemResponse>? response = await bot.ArchiWebHandler.UrlPostToJsonObjectWithSession<SellItemResponse>(request, data: data, referer: referer, requestOptions: WebBrowser.ERequestOptions.ReturnClientErrors | WebBrowser.ERequestOptions.ReturnServerErrors | WebBrowser.ERequestOptions.AllowInvalidBodyOnErrors).ConfigureAwait(false);

		return response?.Content;
	}

	/// <summary>Fetches the cheapest active listings for a market hash name, used by <c>UndercutLowest</c> / <c>LowestListing</c>.</summary>
	/// <param name="bot">A connected bot; the render endpoint is not session-gated but goes through ASF's limiter.</param>
	/// <param name="appID">The market app ID (for Steam community items this is <c>753</c>).</param>
	/// <param name="marketHashName">The <c>market_hash_name</c> of the item.</param>
	/// <returns>Parsed listing data, or <see langword="null"/> on failure.</returns>
	internal static async Task<ListingsRenderResponse?> GetRender(Bot bot, uint appID, string marketHashName) {
		ArgumentNullException.ThrowIfNull(bot);
		ArgumentException.ThrowIfNullOrEmpty(marketHashName);

		Uri request = new(ArchiSteamFarm.Steam.Integration.ArchiWebHandler.SteamCommunityURL, $"/market/listings/{appID}/{Uri.EscapeDataString(marketHashName)}/render/");

		ObjectResponse<ListingsRenderResponse>? response = await bot.ArchiWebHandler.UrlGetToJsonObjectWithSession<ListingsRenderResponse>(request, requestOptions: WebBrowser.ERequestOptions.ReturnClientErrors | WebBrowser.ERequestOptions.ReturnServerErrors | WebBrowser.ERequestOptions.AllowInvalidBodyOnErrors).ConfigureAwait(false);

		return response?.Content;
	}

	/// <summary>Fetches the price overview (lowest/median/volume) for a market hash name. Limited to 20/min, 1000/day — callers must cache.</summary>
	internal static async Task<PriceOverviewResponse?> GetPriceOverview(Bot bot, uint appID, string marketHashName) {
		ArgumentNullException.ThrowIfNull(bot);
		ArgumentException.ThrowIfNullOrEmpty(marketHashName);

		Uri request = new(ArchiSteamFarm.Steam.Integration.ArchiWebHandler.SteamCommunityURL, $"/market/priceoverview/?appid={appID}&market_hash_name={Uri.EscapeDataString(marketHashName)}");

		ObjectResponse<PriceOverviewResponse>? response = await bot.ArchiWebHandler.UrlGetToJsonObjectWithSession<PriceOverviewResponse>(request, requestOptions: WebBrowser.ERequestOptions.ReturnClientErrors | WebBrowser.ERequestOptions.ReturnServerErrors | WebBrowser.ERequestOptions.AllowInvalidBodyOnErrors).ConfigureAwait(false);

		return response?.Content;
	}

	/// <summary>Fetches the buy-order histogram for a market hash name, used by <c>HighestBuyOrder</c>.</summary>
	internal static async Task<ItemOrdersHistogramResponse?> GetItemOrdersHistogram(Bot bot, string marketHashName) {
		ArgumentNullException.ThrowIfNull(bot);
		ArgumentException.ThrowIfNullOrEmpty(marketHashName);

		Uri request = new(ArchiSteamFarm.Steam.Integration.ArchiWebHandler.SteamCommunityURL, $"/market/itemordershistogram/?country=US&language=english&currency=1&item_name={Uri.EscapeDataString(marketHashName)}&two_factor=0");

		ObjectResponse<ItemOrdersHistogramResponse>? response = await bot.ArchiWebHandler.UrlGetToJsonObjectWithSession<ItemOrdersHistogramResponse>(request, requestOptions: WebBrowser.ERequestOptions.ReturnClientErrors | WebBrowser.ERequestOptions.ReturnServerErrors | WebBrowser.ERequestOptions.AllowInvalidBodyOnErrors).ConfigureAwait(false);

		return response?.Content;
	}
}

/// <summary>Response from <c>/market/sellitem/</c>.</summary>
[SuppressMessage("Performance", "CA1812", Justification = "Instantiated by System.Text.Json deserialization via reflection, not by a constructor the analyzer can see.")]
internal sealed class SellItemResponse {
	[JsonInclude]
	[JsonPropertyName("success")]
	public bool Success { get; private set; }

	[JsonInclude]
	[JsonPropertyName("needs_mobile_confirmation")]
	public bool NeedsMobileConfirmation { get; private set; }

	[JsonInclude]
	[JsonPropertyName("message")]
	public string? Message { get; private set; }
}

/// <summary>Partial shape of the <c>/market/listings/&lt;app&gt;/&lt;hash&gt;/render/</c> response.</summary>
[SuppressMessage("Performance", "CA1812", Justification = "Instantiated by System.Text.Json deserialization via reflection, not by a constructor the analyzer can see.")]
internal sealed class ListingsRenderResponse {
	/// <summary>Map of listing ID to listing info. Only <c>converted_*</c> price fields are read.</summary>
	[JsonInclude]
	[JsonPropertyName("listinginfo")]
	public Dictionary<string, ListingInfo>? ListingInfo { get; private set; }
}

/// <summary>One active listing from the <c>render</c> response; only the converted-price fields are read.</summary>
[SuppressMessage("Performance", "CA1812", Justification = "Instantiated by System.Text.Json deserialization via reflection, not by a constructor the analyzer can see.")]
internal sealed class ListingInfo {
	[JsonInclude]
	[JsonPropertyName("converted_price")]
	public ulong ConvertedPrice { get; private set; }

	[JsonInclude]
	[JsonPropertyName("converted_fee")]
	public ulong ConvertedFee { get; private set; }

	[JsonInclude]
	[JsonPropertyName("converted_publisher_fee")]
	public ulong ConvertedPublisherFee { get; private set; }
}

/// <summary>Response from <c>/market/priceoverview/</c>. Prices are currency-formatted strings ("Starting at: $0.05").</summary>
[SuppressMessage("Performance", "CA1812", Justification = "Instantiated by System.Text.Json deserialization via reflection, not by a constructor the analyzer can see.")]
internal sealed class PriceOverviewResponse {
	[JsonInclude]
	[JsonPropertyName("success")]
	public bool Success { get; private set; }

	[JsonInclude]
	[JsonPropertyName("lowest_price")]
	public string? LowestPrice { get; private set; }

	[JsonInclude]
	[JsonPropertyName("median_price")]
	public string? MedianPrice { get; private set; }

	[JsonInclude]
	[JsonPropertyName("volume")]
	public uint Volume { get; private set; }
}

/// <summary>Response from <c>/market/itemordershistogram/</c>.</summary>
[SuppressMessage("Performance", "CA1812", Justification = "Instantiated by System.Text.Json deserialization via reflection, not by a constructor the analyzer can see.")]
internal sealed class ItemOrdersHistogramResponse {
	[JsonInclude]
	[JsonPropertyName("success")]
	public bool Success { get; private set; }

	/// <summary>Buy orders as <c>[priceCents, quantity, ...]</c> pairs, sorted highest price first.</summary>
	[JsonInclude]
	[JsonPropertyName("buy_order_graph")]
	public List<List<decimal>>? BuyOrderGraph { get; private set; }
}