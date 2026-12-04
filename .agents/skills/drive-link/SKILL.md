---
name: drive-link
description: Give the user's own Link a command when the user asks for it - a new task, the latest task handed to Claude Code, or words to a task's session, through UI Automation. Only on the user's explicit request; never start agents unasked.
---

# Drive the user's Link

The user sometimes asks to give a task to an agent *through Link* ("дай через Link команду claude"), not from this chat.
Link is driven through UI Automation, as a user would click it. Only on such a request: an agent Claude starts
unasked is refused, and Link's agents spend the user's limits.

## Hand the latest task over to Claude Code

1. Link runs and shows the project wanted (`rebuild-link` starts it; the scripts bring a Link hidden in the tray
   forward).
2. Write the user's words for the agent into a UTF-8 file (they are appended to the brief Link builds from the task).
3. First without Run, to see the card:
   ```powershell
   & .agents\skills\drive-link\handoff.ps1 -Project <name> -Extra <words.txt> -NoRun
   ```
   It waits until nobody has typed for 15 s (Link's window takes the keyboard), brings Link forward, the newest
   task, Hand off ▾ → Claude Code · new session, and appends the words to the brief.
4. Read the card through UIA (ProviderCombo, ModelCombo, EffortCombo, AccessCombo, the end of GoalBox), then invoke
   `RunButton`. The task's row shows it running; its `[Agent]` line comes to link.log at the end.

## Give a new task

```powershell
& .agents\skills\drive-link\newtask.ps1 -Project <name> -Goal <goal.txt> [-Agent 'Claude Code'|Pi] [-Model glm-5.4] [-Effort Low] [-NoRun]
```
It waits for 15 s without typing, brings Link forward, switches the window's project on its project tabs when another one
shows, New task, picks the agent, then the model and effort (names as the card's lists start) if asked, puts the goal from the UTF-8 file into `GoalBox`, prints the card (agent, model, effort, access, plan first,
what goes along) and presses Run. After `-NoRun` the card stays open: invoke `RunButton` once it is right.

## Add a folder as a project

```powershell
& .agents\skills\drive-link\addproject.ps1 -Folder <absolute path>
```
It presses + on the project tabs and fills the folder dialog. Each call makes a new project, even for a folder Link
already has, and an open New task card is dropped: check the project tabs first.

## Send words to a task's session

```powershell
& .agents\skills\drive-link\reply.ps1 -Project <name> -Words <words.txt> [-NoSend]
```
It waits for 15 s without typing, brings Link forward — the task Link shows, or else the newest of the list —
puts the words into `ReplyBox` and invokes `ContinueButton` (Send). It prints the task's goal and whether the `Plan mode ✕`
chip shows: while it does, the session only plans, so a reply that should do the work comes after a click on it.

## Pitfalls

- PowerShell 5.1 reads the script as ANSI: it stays ASCII, the words come from the file.
- Link in the tray is not in the UIA tree: a second Link.exe brings the running one forward (the
  scripts do it).
- Watch the run in the agent's own session log (`agent-token-review`), not in the editor or the workspace: the agent
  owns them while it works.
- The newest task is the list's first row only when no Link-own run (a map) is shown above it.
- Pictures of the screen show whatever is on top; read texts through UIA instead.
