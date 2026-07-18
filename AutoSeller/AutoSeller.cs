using System;
using System.Collections.Generic;
using System.Composition;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Threading.Tasks;
using ArchiSteamFarm.Core;
using ArchiSteamFarm.Helpers.Json;
using ArchiSteamFarm.Plugins.Interfaces;
using ArchiSteamFarm.Steam;
using AutoSeller.Localization;
using SteamKit2;

namespace AutoSeller;

/// <summary>
/// ASF plugin that automatically sells Steam Community Market drops for bots whose 2FA is managed by ASF.
/// </summary>
// The entry type intentionally shares the plugin/assembly/namespace name "AutoSeller", mirroring the
// established ArchiSteamFarm plugin convention (e.g. the FreePackages plugin). Renaming would either
// change the user-facing plugin name or introduce a divergent literal, so the namespace clash is accepted.
[SuppressMessage("Naming", "CA1724", Justification = "Type name intentionally matches the plugin, assembly, and namespace name, mirroring the ArchiSteamFarm plugin convention (e.g. FreePackages).")]
[Export(typeof(IPlugin))]
public sealed class AutoSeller : IASF, IBotModules, IBotCardsFarmerInfo, IBotConnection, IBotCommand2, IGitHubPluginUpdates {
	/// <summary>The GitHub <c>owner/repo</c> used by ASF's plugin auto-update mechanism.</summary>
	public string Name => nameof(AutoSeller);
	public string RepositoryName => "4q4r/AutoSeller";
	public Version Version => typeof(AutoSeller).Assembly.GetName().Version ?? new Version("0");

	/// <summary>Global configuration loaded once from <c>AutoSeller.json</c> (ASF-level additional properties).</summary>
	internal static GlobalConfig? GlobalConfig;

	/// <summary>Runtime DryRun override set by the <c>sellerdryrun</c> command; when non-null it takes precedence over <see cref="GlobalConfig"/>.</summary>
	internal static bool? DryRunOverride;

	/// <summary>Emitted once by ASF after all plugins are loaded.</summary>
	public Task OnLoaded() {
		ASF.ArchiLogger.LogGenericInfo(Strings.PluginLoaded);

		return Task.CompletedTask;
	}

	/// <summary>Dispatches a chat/console command to the static <see cref="Commands"/> router.</summary>
	/// <param name="bot">The bot that received the command, or the targeted bot for the <c>!cmd botName</c> form.</param>
	/// <param name="access">The caller's access level.</param>
	/// <param name="message">The full message text.</param>
	/// <param name="args">The tokenized message (args[0] is the command name).</param>
	/// <param name="steamID">The steamID of the caller.</param>
	/// <returns>A formatted response string, or <see langword="null"/> to stay silent.</returns>
	public Task<string?> OnBotCommand(Bot bot, EAccess access, string message, string[] args, ulong steamID = 0) {
		ArgumentNullException.ThrowIfNull(args);

		return Commands.Response(bot, access, steamID, message, args);
	}

	/// <summary>Global init: reads <see cref="GlobalConfig"/> from ASF-level additional properties.</summary>
	public Task OnASFInit(IReadOnlyDictionary<string, JsonElement>? additionalConfigProperties = null) {
		GlobalConfig = GlobalConfig.Load(additionalConfigProperties) ?? GlobalConfig.Default();
		ASF.ArchiLogger.LogGenericInfo(string.Format(CultureInfo.InvariantCulture, Formats.GlobalDryRun, GlobalConfig.DryRun ? "true" : "false"));

		return Task.CompletedTask;
	}

	/// <summary>Per-bot init: reads <c>EnableAutoSeller</c> and <c>AutoSellerRules</c> from <c>BotName.json</c>.</summary>
	/// <remarks>Bots without ASF-managed 2FA are skipped with a warning — Market-listing confirmation requires the authenticator.</remarks>
	public async Task OnBotInitModules(Bot bot, IReadOnlyDictionary<string, JsonElement>? additionalConfigProperties = null) {
		ArgumentNullException.ThrowIfNull(bot);

		if (additionalConfigProperties == null) {
			return;
		}

		bool isEnabled = false;
		List<SellRule> rules = new();

		foreach (KeyValuePair<string, JsonElement> property in additionalConfigProperties) {
			switch (property.Key) {
				case "EnableAutoSeller" when property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False:
					isEnabled = property.Value.GetBoolean();
					break;

				case "AutoSellerRules" when property.Value.ValueKind == JsonValueKind.Array:
					List<SellRule>? parsed = property.Value.ToJsonObject<List<SellRule>>();
					if (parsed != null) {
						rules.AddRange(parsed);
					}

					break;
			}
		}

		if (!isEnabled) {
			// Tearing down any prior handler makes "disable" take effect immediately, not on the next ASF restart.
			SellerHandler.RemoveHandler(bot);
			bot.ArchiLogger.LogGenericDebug(string.Format(CultureInfo.InvariantCulture, Formats.DisabledByConfig, bot.BotName));

			return;
		}

		// The mobile authenticator is mandatory: without it, HandleTwoFactorAuthenticationConfirmations
		// returns BotNoASFAuthenticator and freshly created sell listings can never be confirmed.
		if (!bot.HasMobileAuthenticator) {
			// A bot that lost ASF-managed 2FA since it was enabled must also have its handler torn down.
			SellerHandler.RemoveHandler(bot);
			bot.ArchiLogger.LogGenericWarning(Strings.DisabledNo2FA);

			return;
		}

		await SellerHandler.AddHandler(bot, rules).ConfigureAwait(false);
		bot.ArchiLogger.LogGenericInfo(string.Format(CultureInfo.InvariantCulture, Formats.EnabledForBot, bot.BotName, rules.Count));
	}

	/// <summary>Primary trigger: sell newly farmed drops as soon as ASF finishes card farming.</summary>
	/// <remarks><paramref name="farmedSomething"/> only gates whether a run is worth starting; the DryRun flag comes from <see cref="GlobalConfig"/> inside <see cref="SellerHandler.RunSell"/>. The run is fire-and-forget so ASF's farming flow is not blocked on the network-bound sell pass.</remarks>
	public Task OnBotFarmingFinished(Bot bot, bool farmedSomething) {
		if (farmedSomething) {
			Utilities.InBackground(async () => await SellerHandler.RunSell(bot, false).ConfigureAwait(false));
		}

		return Task.CompletedTask;
	}

	/// <summary>Called by ASF when card farming starts. AutoSeller has nothing to do at this point — selling is driven by <see cref="OnBotFarmingFinished"/>.</summary>
	public Task OnBotFarmingStarted(Bot bot) => Task.CompletedTask;

	/// <summary>Called by ASF when card farming stops. AutoSeller sells on finish, so this is a no-op.</summary>
	public Task OnBotFarmingStopped(Bot bot) => Task.CompletedTask;

	/// <summary>Called by ASF when a bot logs on to Steam. Resumes the backstop timer that <see cref="OnBotDisconnected"/> paused.</summary>
	/// <remarks>ASF does not re-run <see cref="OnBotInitModules"/> on reconnect, so the handler must survive disconnects; this is where its timer is restarted.</remarks>
	public Task OnBotLoggedOn(Bot bot) {
		SellerHandler.OnBotLoggedOn(bot);

		return Task.CompletedTask;
	}

	/// <summary>Pauses (does not destroy) the bot's handler so a transient Steam disconnect does not permanently disable AutoSeller; <see cref="OnBotLoggedOn"/> resumes it on reconnect.</summary>
	public Task OnBotDisconnected(Bot bot, EResult reason) {
		SellerHandler.OnBotDisconnected(bot);

		return Task.CompletedTask;
	}
}