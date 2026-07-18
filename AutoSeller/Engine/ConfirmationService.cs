using System.Threading.Tasks;
using ArchiSteamFarm.Steam;
using SteamKit2;

namespace AutoSeller;

/// <summary>Accepts all pending Steam-confirmed Market-listing confirmations for a bot in a single call.</summary>
internal static class ConfirmationService {
	/// <summary>Accepts every pending Market-listing confirmation owned by <paramref name="bot"/>.</summary>
	/// <remarks>
	/// <para>Passing <see langword="null"/> for the creator-ID filter makes ASF accept all confirmations of the
	/// <see cref="EMobileConfirmationType.MarketListing"/> type for the bot. This is deliberate: a Steam
	/// Market-listing confirmation is always a "yes, list this item" decision — cancelling a listing never
	/// produces a confirmation — so every pending confirmation of this type is an item the account holder
	/// already chose to sell. By enabling AutoSeller the operator has authorized bulk-confirming exactly that.</para>
	/// <para>Trade and other confirmation types are untouched because <see cref="EMobileConfirmationType.MarketListing"/>
	/// scopes the call to listings only.</para>
	/// </remarks>
	internal static async Task<(bool Success, string Message)> ConfirmMarketListings(Bot bot) {
		(bool success, _, string message) = await bot.Actions.HandleTwoFactorAuthenticationConfirmations(true, EMobileConfirmationType.MarketListing, null, true).ConfigureAwait(false);

		return (success, message);
	}
}