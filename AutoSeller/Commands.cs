using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using ArchiSteamFarm.Core;
using ArchiSteamFarm.Steam;
using AutoSeller.Localization;

namespace AutoSeller;

/// <summary>Routes the <c>sellnow</c>, <c>sellerstatus</c>, and <c>sellerdryrun</c> chat/console commands to the per-bot handlers.</summary>
internal static class Commands {
	/// <summary>Entry point invoked from <see cref="AutoSeller.OnBotCommand"/>; returns a formatted response, or <see langword="null"/> to stay silent.</summary>
	/// <param name="bot">The bot that received the command, or the targeted bot for the <c>!cmd botName</c> form.</param>
	/// <param name="access">The caller's access level.</param>
	/// <param name="steamID">The steamID of the caller.</param>
	/// <param name="message">The full message text.</param>
	/// <param name="args">The tokenized message (args[0] is the command name).</param>
	internal static async Task<string?> Response(Bot bot, EAccess access, ulong steamID, string message, string[] args) {
		if (!Enum.IsDefined(access)) {
			throw new InvalidEnumArgumentException(nameof(access), (int) access, typeof(EAccess));
		}

		if (string.IsNullOrEmpty(message)) {
			return null;
		}

		switch (args.Length) {
			case 0:
				// The IBotCommand2 contract does not guarantee args[0]; an empty token list has no command to dispatch.
				return null;
			case 1:
				switch (args[0].ToUpperInvariant()) {
					case "SELLNOW" when access >= EAccess.Master:
						return await ResponseSellNow(bot, access).ConfigureAwait(false);

					case "SELLERSTATUS" when access >= EAccess.Master:
						return ResponseSellerStatus(bot, access);

					case "SELLERDRYRUN" when access >= EAccess.Master:
						return ResponseSellerDryRunUsage();

					default:
						return null;
				}
			default:
				switch (args[0].ToUpperInvariant()) {
					case "SELLNOW" when access >= EAccess.Master:
						return await ResponseSellNow(access, steamID, args[1]).ConfigureAwait(false);

					case "SELLERSTATUS" when access >= EAccess.Master:
						return ResponseSellerStatus(access, steamID, args[1]);

					case "SELLERDRYRUN" when access >= EAccess.Master:
						return ResponseSellerDryRun(access, args);

					default:
						return null;
				}
		}
	}

	/// <summary>Runs a (real, non-dry) sell pass now for a single bot.</summary>
	private static async Task<string?> ResponseSellNow(Bot bot, EAccess access) {
		if (access < EAccess.Master) {
			return null;
		}

		if (!bot.IsConnectedAndLoggedOn) {
			return FormatBotResponse(bot, ArchiSteamFarm.Localization.Strings.BotNotConnected);
		}

		if (!SellerHandler.IsEnabled(bot)) {
			return FormatBotResponse(bot, Strings.PluginNotEnabled);
		}

		// Fire-and-forget so the command returns immediately; the run is serialized inside SellerHandler.
		Utilities.InBackground(async () => await SellerHandler.RunSell(bot, false).ConfigureAwait(false));

		return FormatBotResponse(bot, string.Format(CultureInfo.InvariantCulture, Formats.SellNowStarted, bot.BotName));
	}

	private static async Task<string?> ResponseSellNow(EAccess access, ulong steamID, string botNames) {
		if (string.IsNullOrEmpty(botNames)) {
			throw new ArgumentNullException(nameof(botNames));
		}

		HashSet<Bot>? bots = Bot.GetBots(botNames);

		if (bots == null || bots.Count == 0) {
			return access >= EAccess.Owner ? FormatStaticResponse(string.Format(CultureInfo.InvariantCulture, Formats.BotNotFound, botNames)) : null;
		}

		IEnumerable<Task<string?>> results = bots.Select(bot => ResponseSellNow(bot, ArchiSteamFarm.Steam.Interaction.Commands.GetProxyAccess(bot, access, steamID)));

		List<string?> responses = new(await Task.WhenAll(results).ConfigureAwait(false));

		responses = responses.Where(static result => !string.IsNullOrEmpty(result)).ToList();

		return responses.Count > 0 ? string.Join(Environment.NewLine, responses) : null;
	}

	/// <summary>Returns the AutoSeller status for a single bot.</summary>
	private static string? ResponseSellerStatus(Bot bot, EAccess access) {
		if (access < EAccess.Master) {
			return null;
		}

		if (!SellerHandler.IsEnabled(bot)) {
			return FormatBotResponse(bot, Strings.PluginNotEnabled);
		}

		return FormatBotResponse(bot, SellerHandler.GetStatus(bot) ?? Strings.PluginNotEnabled);
	}

	private static string? ResponseSellerStatus(EAccess access, ulong steamID, string botNames) {
		if (string.IsNullOrEmpty(botNames)) {
			throw new ArgumentNullException(nameof(botNames));
		}

		HashSet<Bot>? bots = Bot.GetBots(botNames);

		if (bots == null || bots.Count == 0) {
			return access >= EAccess.Owner ? FormatStaticResponse(string.Format(CultureInfo.InvariantCulture, Formats.BotNotFound, botNames)) : null;
		}

		IEnumerable<string?> results = bots.Select(bot => ResponseSellerStatus(bot, ArchiSteamFarm.Steam.Interaction.Commands.GetProxyAccess(bot, access, steamID)));

		List<string?> responses = new(results.Where(static result => !string.IsNullOrEmpty(result)));

		return responses.Count > 0 ? string.Join(Environment.NewLine, responses) : null;
	}

	/// <summary>Toggles the global DryRun override: <c>sellerdryrun on|off</c>.</summary>
	private static string? ResponseSellerDryRun(EAccess access, string[] args) {
		if (access < EAccess.Master) {
			return null;
		}

		if (args.Length < 2) {
			return ResponseSellerDryRunUsage();
		}

		string value = args[1].ToUpperInvariant();

		switch (value) {
			case "ON" or "TRUE" or "1":
				AutoSeller.DryRunOverride = true;
				break;
			case "OFF" or "FALSE" or "0":
				AutoSeller.DryRunOverride = false;
				break;
			default:
				return ResponseSellerDryRunUsage();
		}

		return FormatStaticResponse(string.Format(CultureInfo.InvariantCulture, Formats.DryRunToggled, AutoSeller.DryRunOverride.Value ? "true" : "false"));
	}

	private static string ResponseSellerDryRunUsage() => FormatStaticResponse("Usage: sellerdryrun on|off");

	internal static string FormatStaticResponse(string response) => ArchiSteamFarm.Steam.Interaction.Commands.FormatStaticResponse(response);
	internal static string FormatBotResponse(Bot bot, string response) => bot.Commands.FormatBotResponse(response);
}