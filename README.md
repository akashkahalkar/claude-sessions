# claude-sessions (`cs`)

A fuzzy picker for every [Claude Code](https://docs.claude.com/en/docs/claude-code) session on your machine, across all projects. Search them, preview them, then resume, fork or delete one.

`claude --resume` only lists sessions for the current folder. `cs` lists sessions from every folder, searches every prompt you typed, and `cd`s into the session's folder before it resumes.

## Requirements

- Python 3.8+ (standard library only)
- [fzf](https://github.com/junegunn/fzf)
- The `claude` CLI on your `PATH`
- macOS or Linux (copy uses `pbcopy`, `wl-copy`, `xclip` or `xsel`, whichever it finds)

## Install

```sh
curl -fsSL https://raw.githubusercontent.com/akashkahalkar/claude-sessions/main/cs -o ~/.local/bin/cs
chmod +x ~/.local/bin/cs
```

Make sure `~/.local/bin` is on your `PATH`.

## Usage

```
cs [query]        open the picker (all projects), optional starting search
cs -H [query]     only sessions started in the current folder
cs -g TEXT        full-text search: sessions whose transcript contains TEXT
cs -l             print the list (no picker)
cs -y ...         delete without asking to confirm (combine with the options above)
```

| Key      | Action                                                        |
|----------|---------------------------------------------------------------|
| `enter`  | resume: `cd` to the session's folder, then `claude --resume <id>` |
| `ctrl-f` | fork: resume with `--fork-session`, the original stays untouched |
| `tab`    | select / unselect a session (`space` does the same while the search box is empty) |
| `ctrl-d` | delete the selected sessions, or the current one if none is selected (asks once to confirm) |
| `ctrl-y` | copy the session id to the clipboard                          |
| `ctrl-/` | toggle the preview                                            |

The search uses exact words: a space means AND and `!` means NOT. It matches the title, the folder and every prompt you typed in the session.

## How it works

`cs` reads the transcripts in `~/.claude/projects/*/*.jsonl` and caches what it parses in `~/.cache/cs-sessions.json`, keyed by each file's mtime and size, so later runs are fast.

**Delete is permanent.** It removes the session's `.jsonl` file and the sibling folder that holds its tool results and subagents. If a session was written in the last minute (it might still be open), `cs` asks a second time before deleting it, even with `-y`.

## Compatibility

Claude Code's transcript format isn't documented and can change. Tested with Claude Code 2.1.332. If titles or prompts stop showing up, please open an issue.

## License

MIT
