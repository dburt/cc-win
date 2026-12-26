# Claude Code + Codex — Session History

A native Windows (WPF / .NET 10) app for browsing your Claude Code and Codex session history
**live**. It reads the `.jsonl` transcripts Claude Code writes under `~/.claude/projects` and
Codex writes under `~/.codex/sessions`, and tails them as they grow, so a session you are running right now streams into the window as it happens.

![the app](docs/screenshot.png)

## What it does

- **Finds every transcript automatically** — `.claude\projects` and `.codex\sessions` under
  `%USERPROFILE%` on Windows *and* under every home in every installed WSL distro, reached over
  `\\wsl.localhost`. Sessions are grouped by project, whichever tool ran them, and sorted
  most-recent-first; the **Claude** and **Codex** pills above the list hide either, and
  **Open** lists only the sessions with a mark.
- **Open sessions are marked** by what they are doing. A project shows the most pressing mark
  among its listed sessions, in this order:

  | Mark | Meaning |
  |---|---|
  | Amber diamond | Waiting for you: a permission or a question |
  | Green dot | Working |
  | Green ring | Running a background command |
  | Faded green dot | Active in the last two minutes; may not be open |
  | Grey ring | Open and idle |

  Claude Code sessions are read from `~/.claude/sessions`, checking that each process is still
  running. Codex sessions, and histories without that folder, only get the faded dot.
- **Subagents nest under the session that started them.** Each has its own transcript, tokens
  and cost; the parent's details show what its subagents cost on top of its own. The call that
  started a subagent has an **Open subagent** link, and the subagent links back.
- **Live tailing.** A one-second poll reads only the bytes appended since the last read, so a
  running session appears turn by turn. **Follow** keeps the view pinned to the newest message and releases automatically
  when you scroll up.
- **Real transcript rendering** — user and assistant messages with lightweight Markdown
  (headings, lists, tables, block quotes, fenced code), collapsible thinking blocks, and each
  tool call paired with its result and a ✓ / ✕ / … status. Commands read as commands rather
  than JSON, and edits as coloured diffs. Pasted and returned screenshots are
  rendered inline, and a date divider marks each new day.
- **Code reviews get their own rendering.** A `ReportFindings` call is a review result, not
  plumbing, so it is not shown as a tool call: findings are grouped by file, each one a card
  whose stripe and chip carry the verdict (confirmed / plausible / applied outcome), and each
  one keeps its **failure scenario** — the evidence for the finding, which the terminal's
  nested-list rendering drops. The collapsed header counts the findings by verdict.
- **Session details** — working directory, git branch, model, elapsed time, message and tool
  counts, cumulative input / output / cache-read / cache-write token usage, and an estimated
  cost at list prices. The estimate is not a bill: it ignores subscriptions and any requests the
  tool did not log, and shows "—" when a model has no known price (`Core/Pricing.cs`).
- **Usage totals** — the **Usage** button adds up tokens and estimated cost over 7 days, 30 days
  or all time, by day, tool, model and project, subagents included.
- **Full-text search across every session** — `Ctrl+K` searches message bodies, thinking,
  tool calls and tool output in every transcript it can see, not just the open one. Results
  show the matching text in context with the session and timestamp; clicking one opens that
  session scrolled to that exact message. Sessions whose *content* matched stay listed in the
  tree even when their titles do not. The **All / You / Assistant / Tools** buttons count the
  matches in each group and list just that one.
- **Jump between your own messages** with `Alt+↑` / `Alt+↓`, or the arrows above the transcript.
- **Filters** — `Ctrl+F` searches within the open transcript, and the Thinking / Tools /
  System pills control how much detail is shown. API errors always stay visible.
- **A reading view, light or dark.** Message bodies are set in a serif face with generous line
  height and a fixed reading measure, so a long answer reads like a page rather than a log. The
  appearance button cycles **Auto / Light / Dark** — Auto follows the Windows app theme — and
  the choice is remembered across launches. Switching recolours the running window, title bar
  included, without a restart.
- **Resume in Terminal** opens a new terminal running `claude --resume <id>` or
  `codex resume <id>` for the selected session, in that session's own working directory — and inside the WSL distro the transcript
  came from, when it came from one. A login shell is used because both normally live on a
  PATH a profile sets up, and the shell stays open after the agent exits. A subagent cannot be
  resumed on its own.
- **Export** a session to a file or the clipboard. Markdown always has your prompts; you choose
  how much of the responses (none, the final one of each turn, AI-summarised or all), tool calls
  and thinking to add. Or save the original JSONL. The choices are remembered.
- **Reveal** the `.jsonl` in Explorer, or copy the session id or file path from the copy icons in
  the FILE details.

## Build

Requires the .NET 10 SDK **on Windows** (already present if `dotnet --list-sdks` works from
PowerShell). From WSL:

```bash
./build.sh              # Release; use ./build.sh Debug for a debug build
```

The source can live in WSL, but the build output must land on a Windows drive — Windows
blocks launching an executable straight from a `\\wsl.localhost` path. `build.sh` installs to
`%LOCALAPPDATA%\ClaudeSessions`.

Then run `%LOCALAPPDATA%\ClaudeSessions\ClaudeSessions.exe`.

`./test.sh` runs the parser tests, also with the Windows SDK.

## Shortcuts and the taskbar

```powershell
powershell.exe -ExecutionPolicy Bypass -File tools\install-shortcuts.ps1
```

This creates a **Start Menu** entry (so the app shows up in search and All Apps) and then
*attempts* a taskbar pin. Windows 11 deliberately blocks programmatic pinning for ordinary
Win32 apps — the shell's `taskbarpin` verb is hidden — so the script verifies the result
against the folder the shell really keeps pinned shortcuts in and tells you plainly whether
it took. It will not silently claim success.

When it reports `NOT PINNED`, do the one manual step Windows requires: launch the app, then
right-click its taskbar button → **Pin to taskbar**. It sticks from then on.

`tools\make-icon.ps1` regenerates `app.ico` (the Claude spark on a dark plate) at the nine
sizes Windows asks for. Small sizes are written as 32bpp DIB entries rather than PNG, because
GDI+ and some shell consumers do not decode PNG-compressed icon entries.

## Command line

| Flag | Effect |
|---|---|
| `--session <text>` | Open the first session whose title, id, path or model matches `<text>` |
| `--root <dir>` | Scan an extra history folder — an archived or copied `projects` tree, or a Codex one named `sessions` or `archived_sessions` |
| `--find <text>` | Pre-fill the transcript search, so the session opens filtered and highlighted |
| `--search <text>` | Run a full-text search across all sessions on startup |
| `--open <n>` | With `--search`, jump straight to the nth result (0-based) |
| `--shot <file> [secs]` | Render the window to a PNG after `secs` and exit (used for the screenshot above) |
| `--expand` | With `--shot`, expand tool and thinking blocks before capturing |

## How it reads the transcripts

Each Claude Code session is one append-only `.jsonl` file whose records are heterogeneous: `user` and
`assistant` messages, plus `ai-title`, `last-prompt`, `file-history-*`, `attachment`, `mode`
and others. The app keeps a byte offset per file and an unterminated-line buffer, so a record
that is only half-flushed when the poll fires is never parsed until it is complete.

A few things worth knowing about the format, since they shape what you see:

- A `tool_use` block and its `tool_result` live in **different records** — the result arrives in
  a later `user` record and is matched back by `tool_use_id`. That pairing is stateful, so it
  still works when the two records arrive in different polls.
- One API response is split over **several records**, one per content block, each repeating the
  same `message.id` and `usage`. Usage is counted once per id; adding up records multiplies it.
- A message sent while Claude is mid-turn never becomes a `user` record. It exists only as an
  `attachment` of type `queued_command`.
- Most `user` records are not things you typed: tool results, injected `<system-reminder>`
  context, messages from other agents, compaction summaries and meta turns all use the same role. These are classified as plumbing and shown
  only under the **System** pill, which is why "messages" counts look lower than record counts.
- `thinking` blocks are often present but carry an **empty** `thinking` string (signature only).
  Those are skipped rather than rendered as blank rows, so a session can legitimately show no
  thinking at all.
- The project folder name is the working directory with separators replaced by dashes, which
  is lossy for directories that contain real dashes. The app prefers the authoritative `cwd`
  recorded at the start of a transcript and only falls back to decoding the folder name.
- Subagents are in `<session id>/subagents/agent-*.jsonl`, each with a `.meta.json` beside it
  holding its description, the id of the call that started it, and its parent if that was
  another subagent.

### Codex

`CodexParser` translates a rollout into the same entries, so everything after parsing is shared.

- A rollout records each action twice: `response_item` lines are the raw model traffic, and
  `item_completed` events are what Codex displays. The app shows the second. A rollout from a
  Codex too old to write `item_completed` lists with its tokens but little or no conversation.
- Codex runs tools from inside scripts. Each tool appears as its own row, and the script itself
  only when it called no tool or returned a picture.
- A subagent's file can begin with a copy of its parent's history, which is skipped.
- Messages between agents are encrypted on disk and appear as `[encrypted]`.
- Old rollouts are compressed to `.jsonl.zst`, and thread names are in `session_index.jsonl`.
- Archived sessions (`~/.codex/archived_sessions`) are not scanned; pass that folder to `--root`.

## How search works

There is no persisted index. The first search over a session parses it once into plain-text
records, several files at a time; later searches only open files that have grown, and read just
the new bytes, reusing the same tail
reader as the transcript view. That reuse is load-bearing rather than incidental: because the
index is produced by the *same* timeline builder, a hit's ordinal is exactly the transcript
item's ordinal, which is what lets a result scroll to the right message.

Two consequences worth knowing:

- A tool's output arrives in a later record than its call, so the builder raises an event when
  it pairs them and the index rewrites that record — otherwise tool output would be missing
  from search until the app restarted.
- Retained text is capped (256M characters, roughly 600 MB). The newest sessions are kept, and any that do not
  fit are re-read by each search. Results are capped at 300 per query, and the summary line
  says so explicitly rather than quietly truncating.

Typing filters the session list immediately; the content scan is debounced and runs off the UI
thread, and an in-flight scan is cancelled when the query changes. New sessions appearing
re-run an active query, but a session merely *growing* does not, so results hold still while
you click them.

## How AI summaries work

The app has no model access of its own. The export dialog looks for `claude`, then `llm`, first
where the session came from, then on Windows, then in the other WSL distros. Your prompts and the
responses are sent to the first one found, only when you export with **AI-summarised** chosen.
Claude Code runs Haiku, with no tools and without saving a session; `llm` runs its default model,
without logging. A response of 300 characters or fewer, or one the model skipped, is given as the
turn's final message instead. Summaries are headed "AI summary".

## How theming works

`Theme.xaml` declares one `SolidColorBrush` per themed colour; `ThemePalette` holds the two
colour sets and `ThemeManager` **replaces** those dictionary entries when the theme changes.
Two constraints shaped that design, and both are easy to trip over:

- Every themed colour must be referenced with `DynamicResource`, not `StaticResource`. A
  `StaticResource` resolves once at load and never hears about the swap.
- The brushes cannot simply be recoloured in place. WPF freezes some of them while sealing
  styles and templates, and assigning to a frozen brush throws — so the entry is replaced
  rather than mutated.

`MarkdownBlock` renders into a `FlowDocument`, which bakes in whatever brush instance it is
given, so its code, quote, bullet and link colours are attached with `SetResourceReference`
instead. That also avoids an ordering trap: swapping the foreground rebuilds the document
synchronously, part-way through the swap, while the remaining brushes are still stale.

## Layout

| Path | Contents |
|---|---|
| `Core/Model.cs` | Record and content-block parsing from JSON |
| `Core/SessionTail.cs` | Incremental byte-offset reader; rolling per-session summary |
| `Core/ToolInput.cs` | A tool call's arguments as readable text or a diff |
| `Core/CodexParser.cs` | Codex rollouts → the same records |
| `Core/Agent.cs` | What differs between Claude Code and Codex: names, resume command, parser |
| `Core/Pricing.cs` | List prices and the per-request cost estimate |
| `Core/UsageReport.cs` | Totals across sessions by day, tool, model and project |
| `Core/Timeline.cs` | Records → renderable items, and tool-call/result pairing |
| `Core/SearchIndex.cs` | Lazy per-session text index and the cross-session search |
| `Core/Findings.cs` | Parses a `ReportFindings` call into its own presentable model |
| `Core/SessionRegistry.cs` | Which sessions Claude Code has open, and what each is doing |
| `Core/Scanner.cs` | Lists the transcripts under each root, and whose subagent each is |
| `Core/Discovery.cs` | Windows + WSL history-root discovery |
| `Core/SessionExport.cs` | A session as Markdown, or a copy of its JSONL |
| `Core/Summariser.cs` | Finds and runs `claude` or `llm` to summarise responses |
| `MainViewModel.cs` | Polling, filtering, commands |
| `Ui/MarkdownBlock.cs` | The lightweight Markdown renderer |
| `Ui/DiffView.cs` | Diff text with added and removed lines tinted |
| `MainWindow.xaml` | Layout and the per-item templates |
| `UsageWindow.xaml` | The usage totals window |
| `ExportWindow.xaml`, `ExportViewModel.cs` | The export dialog |
| `Theme.xaml` | Control styles, and the brush keys both palettes fill |
| `Core/ThemePalette.cs` | The light and dark colour sets |
| `Core/ThemeManager.cs` | Runtime theme swapping and OS-theme detection |
| `Core/AppSettings.cs` | The remembered appearance and export choices |
| `tests/` | Parser, pricing, digest and export tests |

The one third-party package is `ZstdSharp.Port`, because .NET 10 cannot read zstd by itself.
