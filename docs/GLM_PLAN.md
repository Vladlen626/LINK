# Claude Code through GLM, and the plan's quota (plan)

The user's aim (02.12.2026): Claude Code CLI works here through GLM (Z.ai's Coding Plan, no Anthropic account), set up
in `~/.claude/settings.json`. Link's Studio must give tasks to Claude Code the same way. And Link must show how much of
the GLM plan is left; a GLM sign-in may be added if that needs one.

The user's decisions (02.12.2026, asked before the work):

- **Link takes the `env` of `~/.claude/settings.json` itself**: the address, the key and the models, with no new fields
  in Settings. GLM models show in the model lists; the Anthropic subscription's limits are not asked.
- **On a third-party endpoint, access Auto runs `claude` with `--permission-mode bypassPermissions`**: the endpoint has
  no server-side classifier for Claude Code's `auto` mode. Edit stays `acceptEdits` with its asks in Link's UI.

State (03.12.2026, 00:20): research and design done, **no repository code changed**. The user paused the work here
("завтра продолжим, не потеряй наработки"): continue with the stages below in one batch.

## What was found (02–03.12.2026)

- **Why a run fails today.** Link starts `claude` with `--setting-sources project,local` and no variables of its own
  (`ClaudeCodeProvider.Arguments`, `EnvironmentVariables`). Claude Code 2.1.334 then loads no user settings, so the
  `env` block never reaches the run: it falls to `claude-opus-5-5`, `apiKeySource: none`, 0 tokens, and ends with
  "Failed to authenticate: this login reached its time limit and cannot be renewed. Run `claude auth login`…".
- **Where the GLM setup lives:** only in the `env` of `~/.claude/settings.json` (729 bytes; keys `env`, `modelSettings`,
  `theme`). Nothing of it is set at the User or Machine level of Windows; `CLAUDE_CONFIG_DIR` is not set; the system
  proxy is off (`ProxyEnable=0`, no `HTTPS_PROXY`) and `api.z.ai` answers a direct request in under a second.
  `env`: `ANTHROPIC_BASE_URL=https://api.z.ai/api/anthropic`, `ANTHROPIC_AUTH_TOKEN` (49 characters),
  `ANTHROPIC_DEFAULT_OPUS_MODEL` and `…_SONNET_MODEL` = `glm-5.4[1m]`, `ANTHROPIC_DEFAULT_HAIKU_MODEL` =
  `glm-5.3-flash[1m]`, `CLAUDE_CODE_AUTO_COMPACT_WINDOW=400000`, `CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC` (**a JSON
  number, 1, not a string**), `DISABLE_TELEMETRY=1`, `CLAUDE_CODE_SIMPLE_SYSTEM_PROMPT=0`,
  `CLAUDE_CODE_MAX_CONTEXT_TOKENS` (7 characters), `API_TIMEOUT_MS=3000000`. No mapping for the family `fable`.
- **What Link has saved** (`%LocalAppData%\Link\settings.json`, `Agent`): `ClaudeModel` and `ClaudeDeep.Model` =
  `claude-opus-5-5`, `ClaudeLight.Model` = `claude-haiku-5-5`, `DefaultAccess` = Auto, `ContextBudget` = 250000,
  `ClaudeAccount` = null. These full names are Anthropic's: on GLM they must reach the CLI as the family alias.
- **Claude Code does not know the plan's quota.** `claude -p /usage` on GLM prints only the session's cost, all zeros;
  the probe sessions' logs hold no `rate_limit` line. GLM answers with Anthropic's `usage` shape, and the model in its
  messages is `glm-5.4`.
- **Z.ai has a quota endpoint of its own** (undocumented; community plugins use it, among them one adapted from Z.ai's
  own `zai-org/zai-coding-plugins`). `GET https://api.z.ai/api/monitor/usage/quota/limit` with the plan's key in
  `Authorization` returned 200 with the raw key, with `Bearer` and with `x-api-key` alike. The answer, as this account
  got it (Lite plan):
  ```json
  {"code":200,"msg":"Operation successful","data":{"limits":[
    {"type":"CREDIT_LIMIT","unit":3,"number":5,"usage":2000,"currentValue":170,"remaining":1829,"percentage":8,"nextResetTime":1796262572436},
    {"type":"CREDIT_LIMIT","unit":6,"number":1,"usage":10000,"currentValue":720,"remaining":9279,"percentage":7,"nextResetTime":1796828233983}],
    "level":"lite"},"success":true}
  ```
  `unit` 3 with `number` 5 is the 5-hour window, `unit` 6 with `number` 1 the week; `usage` is the window's whole,
  `currentValue` what is used, `remaining` what is left, `nextResetTime` Unix milliseconds. The plan measures points,
  not tokens (credits since 31.07.2026; before that it returned token counts, and since 12.02.2026 percentages only),
  so "how many tokens are left" has one honest answer: the points and the share of each window. The same path serves
  the Chinese platform at `https://open.bigmodel.cn`.
- **No GLM sign-in is needed:** the key Claude Code uses is the one the quota endpoint takes. Sources:
  [opencode-glm-quota](https://github.com/guyinwonder168/opencode-glm-quota) (endpoints, the header without `Bearer`),
  [Jiegec's Knowledge Base](https://jia.je/kb/en/software/coding_plan.html) (credits, off-peak, the API's history).
- **Apart from this work:** `MainWindow.Agent.cs` (`SignedOut`, the three regexes at the top) does not know the CLI's
  new wording "this login reached its time limit…", so such an end shows as a service error, not as a sign-in offer.
  To tell the user; to fix only if asked.

## Stages

Line numbers are those of `cf5f6b7`.

### G.1 `Services/ClaudeEndpoint.cs`: what the settings file says

A record of the `env` of the `settings.json` Claude Code runs under, read again only when the file's write time changes
(as `CodexProvider.CachedModels` does, `CodexProvider.cs:82–90`):

- `Variables`: every entry of `env`, strings as they are, numbers and booleans as text, other values left out.
- `Address`: `ANTHROPIC_BASE_URL`, null without one. `Custom`: set, and its host not under `anthropic.com`.
- `Families`: the model each family is mapped to, from `ANTHROPIC_DEFAULT_<FAMILY>_MODEL` for every family of
  `ClaudeCodeProvider.Families` (`opus`, `sonnet`, `haiku`, `fable`).
- `Plan`: a custom address at Z.ai (`api.z.ai`) or BigModel (`*.bigmodel.cn`), the plans whose quota can be asked.
  `Key`: `ANTHROPIC_AUTH_TOKEN`, else `ANTHROPIC_API_KEY`. `Name`: "GLM Coding Plan at api.z.ai", or "API at <host>".
- `Read(folder)` parses the file; a missing file or one that does not read is `ClaudeEndpoint.None`.
- `Of(account)` is the cached read of `ClaudeAccounts.ConfigFolder(account)`: an account's own folder, else
  `CLAUDE_CONFIG_DIR` of Link's environment, else `%USERPROFILE%\.claude`, as Claude Code finds it
  (one new member beside `ClaudeAccounts.Variables`, which then uses it).
- The key stays in memory and goes to the two places that need it, the run's environment and the quota request. It is
  never logged (`AgentProcess` logs no environment) and never shown.

Done when `ClaudeEndpoint.Read` gives the variables, the address and the families of a settings file written for the
test, `None` for a missing or broken file, and reads again only after the file changed.

### G.2 The run: the variables, the models, Auto

In `ClaudeCodeProvider`:

- `EnvironmentVariables` (`:520`) starts from `Endpoint.Variables`, then `AccountVariables(Settings)` (the account's
  `CLAUDE_CONFIG_DIR` wins), then Link's own values as now: a family's model and the budget are Link's where it sets
  them. `--setting-sources project,local` stays: the rest of the user's setup is their harness, not the task's.
- `Models` (`:29`) on a custom address: the families it maps, the first family of each model (Opus and Sonnet both map
  to `glm-5.4[1m]` here, so one entry), labeled `glm-5.4 (Opus family)` (the `[1m]` cut off); a family it does not map
  is left out; with nothing mapped, the list of Anthropic. Settings and the card show GLM models then.
- `Takes(string? model)`, new on `IAgentProvider` (`:38`, a default member that returns the model) and virtual in
  `CliAgentProvider`: a full Claude name (`claude-opus-5-5`) becomes its family's alias (`opus`) where the address maps
  that family; everything else stays. Called by `Arguments` (`:61`, `--model`), by `HelperAgents` (`:131`, `:144`: the
  Light model), by `MainWindow.AgentCard.CardModel` (`:78`, the Standard model, so the card selects it), by `ModelName`
  (`:113`) and by the three Claude model lists of `SettingsWindow.xaml.cs` (`:125–130`). Old tasks and levels that
  saved `claude-haiku-5-5` run on `haiku`, which Claude Code resolves to `glm-5.3-flash[1m]`.
- The permission mode (`:52`): `task.NoStop ? "bypassPermissions" : task.AutoApprove ? Endpoint.Custom ?
  "bypassPermissions" : "auto" : "acceptEdits"`. Link's guard (`Link.Guard`, the PreToolUse hook) still checks every
  tool call, so the rules hold.
- `Capabilities` (`:19`): `SeesCode` is the address's host on a custom address (`HarnessView.cs:145` then reads
  "Subscription · code goes to api.z.ai"); `Subscription` stays true: the plan has usage windows.
- `CheckAsync` (an override): on a custom address `status with { Account = endpoint.Name }` for the account of the
  `setup` it is given, so Settings reads "Signed in as GLM Coding Plan at api.z.ai · 2.1.334".

Done when a task on this machine starts `claude` with the variables of `settings.json`, `--model opus` for the saved
`claude-opus-5-5`, and `bypassPermissions` on Auto; on Anthropic's address nothing changes.

### G.3 The plan's quota, in the places the subscription's windows show

- `AgentLimit` (`Models/AgentModels.cs:309`) gets `string? Left = null`: what remains of the window in the provider's
  own unit, "1,829 of 2,000 points". Older JSON loads without it.
- `ClaudeCodeProvider.PlanLimits(json, now)`: the two windows above as `"5 h"` and `"week"`, the names every part of
  Link already knows; the share used is `currentValue / usage` where both are numbers (finer than the whole-number
  `percentage`), else `percentage`; `Reached` at 100% or nothing left; a window of another kind is skipped.
- `ClaudeCodeProvider.Quota(endpoint, token)`: one `GET {origin}/api/monitor/usage/quota/limit` with
  `Authorization: <key>` (a static `HttpClient`, 10 seconds, the system proxy as .NET finds it). A failed request or
  an answer that is not a plan's gives no windows and one `[Agent]` line without the key. Synchronous on purpose: it
  runs inside the `Task.Run` that `ReadLimitsAsync` and `AfterRun` already have.
- `ReadLimitsAsync` (`:551`): with a plan and a key, the quota; else `/usage` as now. A click on a usage row and the
  account switch in Settings (`App.xaml.cs:310`) go through it.
- `AfterRun` (new override; `CliAgentProvider.cs:140` runs it off the UI thread): with a plan and a key it answers
  `new AgentEvent(AgentEventKind.Limit, "Usage reported") { Limits = quota }`, as Codex does from its session log
  (`CodexProvider.cs:221`). Then the thread's bars, `_limits`, a run's part of a window (`SpentByRun`,
  `MainWindow.Agent.cs:1615`) and the "stopped at the usage limit" way on work with no change in the window code
  (`MainWindow.Thread.cs:300–313`).
- At Link's start, with a plan: `_mainWindow.RefreshLimits(ClaudeCode)` at `ApplicationIdle` priority, as the chat
  page starts (`App.xaml.cs:143`), so the bars open with the plan's own numbers. Never for Anthropic's address: the
  agents' CLIs do not start with Link.
- The rows (`MainWindow.AgentCard.cs:123–148`): the text is `8% · 1,829/2,000 · 14:37` with `Left`, the hint in
  words ("…: 8% used, 1,829 of 2,000 points left, resets 14:37 (as of 14:05)"). `AgentLimits.Describe` (`:136`) adds
  ", 1,829 of 2,000 points left" to a window that has it.

Done when the card and the thread show the plan's two windows after a click, at Link's start and after each run, and
a window that is used up offers the way on at its reset.

### G.4 Tests (`tests/Link.Desktop.Tests`)

- `Program.Main` points `CLAUDE_CONFIG_DIR` at an empty temporary folder for the whole run: the checks that exist
  (`AgentTests.cs:119–125` Claude's models, `:1937–1975` arguments, `:2102–2104` the run's variables) must not depend
  on the `settings.json` of the machine they run on, which here is GLM's.
- New checks, with a settings file written for them: `ClaudeEndpoint.Read` (strings, a number, a missing file, broken
  JSON, a changed file); `Models` and `Takes` on a custom address and on Anthropic's; `Arguments` and
  `EnvironmentVariables` (the variables of the file, Link's on top, `--model opus`, `bypassPermissions` only on a
  custom address, No-stop as before); `PlanLimits` on the answer above and on one that is not a plan's; an older
  `AgentLimit` JSON without `Left` loads.
- Build and run them into the scratchpad, Link open as it is (`.agents/skills/rebuild-link`): `Ошибок: 0` first.

### G.5 Docs, the user's check, the end

- `README.md`: one line under Agents and under Spend about another provider's address, GLM's points and where they show.
  `PROJECT_CONTEXT.md`: the decision and the state.
- The report ends with a short checklist: Settings shows GLM models and "Signed in as GLM Coding Plan at api.z.ai";
  the usage rows show the 5-hour and the weekly window and a click asks anew; a small task on Auto runs on GLM; on
  Edit a command outside the rules is asked in Link; the helpers run on the Flash model.
- Then "Restart Link now?": close the user's Link only on their yes, never while an agent works in it.

## Pitfalls

- **The row's width.** `LimitRowTemplate` (`AgentPanel.xaml:72–87`): the label is 92 px, the bar takes the rest, the
  text column is `Auto` and does not trim: a long text squeezes the bar. That is why the row shows `1,829/2,000` and
  the hint has the words. Look at it in the running Link before choosing the final text.
- **A number in `env`.** Claude Code takes numbers there; Link passes them as text or the run loses them.
- **One unit, two places.** `AgentLimits.Length` and `For` know `"5 h"` and `"week…"`: the plan's windows must keep
  those names.
- **No live model runs** (memory: `agent-cli-runs-blocked`, `no-token-burning-checks`). The one thing still unverified
  is that a run with the variables in its environment, and no user settings, takes the address and the family's model
  from them. It can be checked without a model and without a token: start `claude` with `--setting-sources
  project,local --model opus`, `ANTHROPIC_BASE_URL=http://127.0.0.1:9` and `ANTHROPIC_DEFAULT_OPUS_MODEL=probe[1m]`,
  and read the `system/init` line's `model` and the connection error; a timeout of 40 seconds ends it. In Git Bash set
  `MSYS2_ARG_CONV_EXCL='*'` first, or `/usage` becomes `C:/Program Files/Git/usage`.
- **A big page costs a context.** Read `jia.je` and other long pages through `WebFetch` with a question, not whole.
- **The CLI is a binary now**: the npm package has `bin/`, no `cli.js` to search.

## Open, not in the way

- What `init.model` and `modelUsage` say on GLM (`glm-5.4[1m]`? a `contextWindow`?): the first real run shows it.
- After the switch, each family once adds to a task "Claude Code takes a newer model now: opus: claude-opus-5-5 →
  glm-5.4[1m]" (`NoteResolved`, `MainWindow.Agent.cs:1127`): true as to the names, odd as to "newer". Leave, or word
  it for another address.
- What Claude Code takes for its own model on a custom address when Link names none.

## Leftovers of the probes, to clean at the end

- `%LOCALAPPDATA%\Temp\link-glm-probe\`: `envlevel.ps1`, `quota-probe.js` (asks the quota with the key read in
  memory, never printed), `quota.js`, `peek.js`.
- `~/.claude/projects/C--Users-vladl-AppData-Local-Temp-link-glm-probe\`: the four probe sessions of 02.12.2026 and an
  empty `memory` folder; and
  `~/.claude/projects/C--Users-vladl-projects-LINK/13d3b50d-a814-42ce-8ad4-5f97c8ff33b1.jsonl`, a probe that failed.
  These five are Link's probes and no one else's; no other file there is to be touched.
- The probes spent a little of the plan: one one-word answer, and two prompts that reached the model by mistake.
