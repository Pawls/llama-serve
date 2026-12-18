/**
 * Strata context: gives Pi the context window of the Strata size that is running.
 *
 * Several Strata sizes can share one model id (Qwen4: 1M alone, or 3 slots of 262,144 or 393,216), and models.json has one
 * entry per id, set to the largest. Strata's /health reports the loaded size's `max_context`, so before each prompt
 * this sets the active Strata model's `contextWindow` to it. Pi then compacts at the real limit instead of after
 * Strata's "request exceeds the context window" refusal. Loaded from Pi's settings.json (`extensions`); the reasoning
 * is in F:\AI\llama-serve\README.md § Using it from Pi.
 */

import type { ExtensionAPI, ExtensionContext } from "@earendil-works/pi-coding-agent";

const PROVIDER = "strata";
// Every prompt waits for this read; Strata is on loopback and answers /health from its own thread.
const HEALTH_TIMEOUT_MS = 500;

interface Health {
	model?: string;
	max_context?: number;
}

/** What Strata reports, or null when it is not running, not answering in time, or answering something else. */
async function readHealth(baseUrl: string): Promise<Health | null> {
	try {
		const response = await fetch(new URL("/health", baseUrl), { signal: AbortSignal.timeout(HEALTH_TIMEOUT_MS) });
		return response.ok ? ((await response.json()) as Health) : null;
	} catch {
		return null;
	}
}

export default function (pi: ExtensionAPI) {
	async function sync(ctx: ExtensionContext): Promise<void> {
		const active = ctx.model;
		if (active?.provider !== PROVIDER || !active.baseUrl) return;
		const health = await readHealth(active.baseUrl);
		const live = health?.max_context;
		// Another id in /health means another model is loaded: its size says nothing about this entry.
		if (!live || live <= 0 || health?.model !== active.id || live === active.contextWindow) return;
		const models = ctx.modelRegistry
			.getAll()
			.filter((model) => model.provider === PROVIDER)
			.map((model) => (model.id === active.id ? { ...model, contextWindow: live } : model));
		// Replaces the provider's models; the session takes the active one from the registry again at once.
		pi.registerProvider(PROVIDER, { models });
	}

	pi.on("session_start", async (_event, ctx) => sync(ctx));
	pi.on("model_select", async (_event, ctx) => sync(ctx));
	pi.on("before_agent_start", async (_event, ctx) => {
		await sync(ctx);
	});
}
