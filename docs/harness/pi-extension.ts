// Link's extension for Pi's runs (pi -e): what Link.Guard.exe is to Claude Code as its PreToolUse and Stop hook, plus
// the two things Claude Code does by itself and Pi does not: a long command output is cut to its end, and the session
// is compacted near Link's context budget. Link passes its values in the environment: LINK_GUARD (the guard's path),
// LINK_NO_STOP ("1" on a No-stop run), LINK_CONTEXT_BUDGET (tokens). Any failure here lets the call run: the guard
// never stops work by its own failure.
import type { ExtensionAPI, ExtensionContext } from "@earendil-works/pi-coding-agent";
import { spawnSync } from "node:child_process";
import { mkdirSync, readdirSync, statSync, unlinkSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { isAbsolute, join, resolve } from "node:path";

// Pi's tools under the names the guard knows from Claude Code.
const toolNames: Record<string, string> = {
	read: "Read", write: "Write", edit: "Edit", bash: "Bash", powershell: "PowerShell", grep: "Grep", find: "Glob", ls: "LS",
};

// A command's output longer than this goes to a file, and the agent gets its end: a build's errors and summary are there.
const keptOutput = 10_000;
const outputFolder = join(tmpdir(), "link-pi-output");
const outputKeptDays = 3;

export default function (pi: ExtensionAPI) {
	const guard = process.env.LINK_GUARD;
	const noStop = process.env.LINK_NO_STOP === "1";
	const budget = Number(process.env.LINK_CONTEXT_BUDGET) || 0;
	let compacting = false;
	let compactionFailed = false;

	// Exit 2 is a refusal with its reason on stderr, as for Claude Code; anything else lets it go.
	const ask = (input: object, ctx: ExtensionContext): string | undefined => {
		if (!guard) return undefined;
		try {
			const answer = spawnSync(guard, [], {
				input: JSON.stringify(input),
				encoding: "utf8",
				timeout: 10_000,
				windowsHide: true,
				env: { ...process.env, CLAUDE_PROJECT_DIR: ctx.cwd },
			});
			return answer.status === 2 ? answer.stderr.trim() || undefined : undefined;
		} catch {
			return undefined;
		}
	};

	pi.on("session_start", () => {
		try {
			for (const name of readdirSync(outputFolder)) {
				const file = join(outputFolder, name);
				if (Date.now() - statSync(file).mtimeMs > outputKeptDays * 86_400_000) unlinkSync(file);
			}
		} catch {
			// No folder yet, or a file in use: nothing to clean now.
		}
	});

	pi.on("tool_call", (event, ctx) => {
		try {
			const tool = toolNames[event.toolName];
			if (!tool) return undefined;
			const input = { ...(event.input as Record<string, unknown>) };
			// The guard reads a file by its full path, as Claude Code gives it.
			if (["read", "write", "edit"].includes(event.toolName) && typeof input.path === "string") {
				input.file_path = isAbsolute(input.path) ? input.path : resolve(ctx.cwd, input.path);
			}
			const why = ask({
				tool_name: tool,
				tool_input: input,
				cwd: ctx.cwd,
				session_id: ctx.sessionManager.getSessionId(),
				permission_mode: noStop ? "bypassPermissions" : "default",
			}, ctx);
			return why ? { block: true, reason: why } : undefined;
		} catch {
			return undefined;
		}
	});

	// Before a long session that changed files ends, it is asked once what to keep (HarnessGuard.Stop).
	pi.on("agent_before_settle", (event, ctx) => {
		try {
			const why = ask({ hook_event_name: "Stop", session_id: ctx.sessionManager.getSessionId(), stop_hook_active: false }, ctx);
			if (!why) return undefined;
			return {
				entries: [...event.entries, { type: "custom_message", customType: "link-guard", content: why, display: false }],
				continue: true,
			};
		} catch {
			return undefined;
		}
	});

	// Pi gives the agent up to 50 KB of a command's output, and it stays in the session for every later request.
	pi.on("tool_result", (event, ctx) => {
		try {
			if (event.toolName !== "bash" && event.toolName !== "powershell") return undefined;
			const parts = event.content ?? [];
			if (parts.some((part) => part.type !== "text")) return undefined;
			const text = parts.map((part) => (part as { text: string }).text).join("\n");
			if (text.length <= keptOutput) return undefined;
			mkdirSync(outputFolder, { recursive: true });
			const file = join(outputFolder, `${ctx.sessionManager.getSessionId()}-${event.toolCallId}.txt`.replace(/[^\w.-]/g, "_"));
			writeFileSync(file, text, "utf8");
			const cut = text.length - keptOutput;
			const line = text.indexOf("\n", cut);
			const end = text.slice(line >= 0 ? line + 1 : cut);
			const note = `[Link kept the last ${end.split("\n").length} of ${text.split("\n").length} lines; ` +
				`the whole output is in ${file}: grep it or read a range there.]\n`;
			return { content: [{ type: "text", text: note + end }] };
		} catch {
			return undefined;
		}
	});

	// Pi compacts only near the model's window; Link's budget is the user's choice of where the session stops growing.
	// A compaction that failed is not tried again at every turn: Pi still compacts by itself near the window.
	pi.on("turn_end", (_event, ctx) => {
		if (budget <= 0 || compacting || compactionFailed) return;
		const tokens = ctx.getContextUsage()?.tokens;
		if (tokens == null || tokens <= budget) return;
		compacting = true;
		ctx.compact({
			onComplete: () => { compacting = false; },
			onError: () => { compacting = false; compactionFailed = true; },
		});
	});
}
