using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using ArchiSteamFarm.Steam;
using AutoSeller.Localization;

namespace AutoSeller;

/// <summary>Owns one bot's <see cref="SellerHandler"/>: its rules, cache, pricing service, and the backstop <see cref="Timer"/> that fires <see cref="RunSell"/> every <see cref="GlobalConfig.RunIntervalMinutes"/>.</summary>
internal sealed class SellerHandler : IDisposable {
	private static readonly object HandlersLock = new();
	private static readonly ConcurrentDictionary<string, SellerHandler> Handlers = new(StringComparer.Ordinal);

	private readonly Bot Bot;
	private readonly IReadOnlyList<SellRule> Rules;
	private readonly SellerCache Cache;
	private readonly PricingService Pricing;
	private readonly Timer RunTimer;
	private readonly SemaphoreSlim RunSemaphore = new(1, 1);

	/// <summary>Backstop interval, or <see cref="TimeSpan.Zero"/> when the backstop timer is disabled.</summary>
	private readonly TimeSpan RunInterval;

	/// <summary>Guard for idempotent disposal (a handler may be swapped out while a prior dispose is still draining an in-flight run).</summary>
	private int disposed;

	private SellerHandler(Bot bot, IReadOnlyList<SellRule> rules, SellerCache cache, PricingService pricing, GlobalConfig config) {
		ArgumentNullException.ThrowIfNull(bot);
		ArgumentNullException.ThrowIfNull(rules);
		ArgumentNullException.ThrowIfNull(cache);
		ArgumentNullException.ThrowIfNull(pricing);
		ArgumentNullException.ThrowIfNull(config);

		Bot = bot;
		Rules = rules;
		Cache = cache;
		Pricing = pricing;

		// RunIntervalMinutes of 0 disables the backstop timer (only OnBotFarmingFinished and `sellnow` trigger runs): both dueTime and period are infinite.
		RunInterval = TimeSpan.FromMinutes(config.RunIntervalMinutes);
		TimeSpan interval = RunInterval > TimeSpan.Zero ? RunInterval : Timeout.InfiniteTimeSpan;
		RunTimer = new Timer(_ => _ = RunSell(Bot, false), null, interval, interval);
	}

	/// <summary>Creates and registers a handler for <paramref name="bot"/>, atomically replacing any prior handler for the same bot (e.g. after a config reload).</summary>
	/// <param name="rules">Per-bot sell rules parsed from <c>AutoSellerRules</c>.</param>
	internal static async Task AddHandler(Bot bot, IReadOnlyList<SellRule> rules) {
		ArgumentNullException.ThrowIfNull(bot);
		ArgumentNullException.ThrowIfNull(rules);

		// Build the handler's dependencies outside the lock (cache load is async I/O).
		string cachePath = Bot.GetFilePath($"{bot.BotName}_AutoSeller", Bot.EFileType.Database);
		SellerCache cache = await SellerCache.CreateOrLoad(cachePath).ConfigureAwait(false);
		PricingService pricing = new(bot, AutoSeller.GlobalConfig?.PriceCacheTtlMinutes ?? 60);

		SellerHandler handler = new(bot, rules, cache, pricing, AutoSeller.GlobalConfig ?? GlobalConfig.Default());

		// Atomic swap: replace and remove the prior handler under the lock so two concurrent AddHandler calls for the
		// same bot cannot both leak a Timer (the loser is disposed, the winner stays in the dictionary).
		SellerHandler? previous;
		lock (HandlersLock) {
			Handlers.TryGetValue(bot.BotName, out previous);
			Handlers[bot.BotName] = handler;
		}

		// Dispose the prior handler outside the lock: Dispose drains any in-flight run, which can outlive the lock.
		previous?.Dispose();
	}

	/// <summary>Runs one sell pass for <paramref name="bot"/> using its registered handler. No-op when the bot has no handler.</summary>
	/// <param name="dryRun">When <see langword="true"/>, forces a dry run for this call regardless of the global override.</param>
	internal static async Task RunSell(Bot bot, bool dryRun) {
		ArgumentNullException.ThrowIfNull(bot);

		if (!Handlers.TryGetValue(bot.BotName, out SellerHandler? handler)) {
			return;
		}

		// Serialize runs per bot so OnBotFarmingFinished, the backstop timer, and `sellnow` never overlap.
		// ObjectDisposedException is expected if the handler was swapped out (config reload) while we waited.
		try {
			await handler.RunSemaphore.WaitAsync().ConfigureAwait(false);
		} catch (ObjectDisposedException) {
			return;
		}

		try {
			bool effectiveDryRun = dryRun || (AutoSeller.DryRunOverride ?? (AutoSeller.GlobalConfig?.DryRun ?? true));

			SellEngine engine = new(handler.Bot, handler.Rules, AutoSeller.GlobalConfig ?? GlobalConfig.Default(), handler.Cache, handler.Pricing);
			string summary = await engine.Run(effectiveDryRun).ConfigureAwait(false);

			bot.ArchiLogger.LogGenericInfo(summary);
		} catch (Exception e) {
			bot.ArchiLogger.LogGenericException(e);
		} finally {
			handler.RunSemaphore.Release();
		}
	}

	/// <summary>Returns <see langword="true"/> when a handler is registered for <paramref name="bot"/> (i.e. AutoSeller is active for it).</summary>
	internal static bool IsEnabled(Bot bot) {
		ArgumentNullException.ThrowIfNull(bot);

		return Handlers.ContainsKey(bot.BotName);
	}

	/// <summary>Returns a one-line status string for <paramref name="bot"/>, or <see langword="null"/> when AutoSeller is not enabled for it.</summary>
	internal static string? GetStatus(Bot bot) {
		ArgumentNullException.ThrowIfNull(bot);

		if (!Handlers.TryGetValue(bot.BotName, out SellerHandler? handler)) {
			return null;
		}

		GlobalConfig config = AutoSeller.GlobalConfig ?? GlobalConfig.Default();
		bool dryRun = AutoSeller.DryRunOverride ?? config.DryRun;

		return string.Format(CultureInfo.InvariantCulture, Formats.StatusHeader, bot.BotName, "true", handler.Rules.Count, dryRun ? "true" : "false", handler.Cache.DailyCount, config.MaxListingsPerDay);
	}

	/// <summary>Removes and disposes the handler for <paramref name="bot"/> (if any), so toggling <c>EnableAutoSeller</c> off or removing ASF-managed 2FA takes effect immediately instead of on next restart.</summary>
	internal static void RemoveHandler(Bot bot) {
		ArgumentNullException.ThrowIfNull(bot);

		if (Handlers.TryRemove(bot.BotName, out SellerHandler? handler)) {
			handler.Dispose();
		}
	}

	/// <summary>Pauses the backstop timer for a disconnected bot without destroying its handler, so a transient Steam blip does not permanently disable AutoSeller for that bot.</summary>
	/// <remarks>The handler is retained because ASF auto-reconnects and calls <see cref="Resume"/> on logon; <see cref="OnBotInitModules"/> is not re-invoked on reconnect, so disposing here would leave the bot without a handler until a restart.</remarks>
	internal static void OnBotDisconnected(Bot bot) {
		ArgumentNullException.ThrowIfNull(bot);

		if (Handlers.TryGetValue(bot.BotName, out SellerHandler? handler)) {
			handler.Pause();
		}
	}

	/// <summary>Resumes the backstop timer after <paramref name="bot"/> logs back on to Steam.</summary>
	internal static void OnBotLoggedOn(Bot bot) {
		ArgumentNullException.ThrowIfNull(bot);

		if (Handlers.TryGetValue(bot.BotName, out SellerHandler? handler)) {
			handler.Resume();
		}
	}

	private void Pause() => RunTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

	private void Resume() {
		// No-op when the backstop is disabled (RunIntervalMinutes=0); the timer stays inert.
		if (RunInterval > TimeSpan.Zero) {
			RunTimer.Change(RunInterval, RunInterval);
		}
	}

	public void Dispose() {
		// Idempotent: a handler swapped out by AddHandler may be disposed by two paths racing.
		if (Interlocked.Exchange(ref disposed, 1) == 1) {
			return;
		}

		// Stop new timer callbacks, then drain any in-flight RunSell before tearing down the dependencies it uses
		// (Cache.SaveNow / RunSemaphore.Release), so the run completes against live objects instead of throwing ObjectDisposedException.
		RunTimer.Dispose();

		RunSemaphore.Wait();

		try {
			Cache.Dispose();
		} finally {
			RunSemaphore.Dispose();
		}
	}
}