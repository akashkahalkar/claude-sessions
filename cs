#!/usr/bin/env python3
"""cs: pick a Claude Code session from every project, then resume, fork or delete it.

  cs [query]        open the picker (all projects), optional starting search
  cs -H [query]     only sessions started in the current folder
  cs -g TEXT        full-text search: sessions whose transcript contains TEXT
  cs -l             print the list (no picker)
  cs -y ...         delete without asking to confirm (combine with the options above)

Keys in the picker:
  enter   resume (cd to the session's folder, then `claude --resume <id>`)
  ctrl-f  fork   (resume with --fork-session, original stays untouched)
  tab     select / unselect (space does the same while the search box is empty)
  ctrl-d  delete the selected sessions, or the current one if none is selected
          (asks once to confirm; with -y it doesn't, except for sessions written in the last minute)
  ctrl-y  copy session id to clipboard
  ctrl-/  toggle preview
The search (exact words, space = AND, ! = NOT) matches title, folder and every prompt you typed in the session.
"""
import json, os, shutil, subprocess, sys, time
from datetime import datetime, timezone

ROOT = os.path.expanduser("~/.claude/projects")
CACHE = os.path.expanduser("~/.cache/cs-sessions.json")
SELF = os.path.abspath(__file__)


def user_text(o):
    if o.get("type") != "user" or o.get("isMeta") or o.get("isSidechain"):
        return None
    m = (o.get("message") or {}).get("content")
    if isinstance(m, list):
        m = " ".join(x.get("text", "") for x in m if isinstance(x, dict) and x.get("type") == "text")
    if not isinstance(m, str):
        return None
    m = m.strip()
    if not m or m.startswith("<") or m.startswith("[Request interrupted"):
        return None
    return m


def parse(path):
    info = {"id": os.path.basename(path)[:-6], "path": path, "cwd": None, "name": None,
            "ai": None, "first": None, "last": None, "prompts": [], "msgs": 0}
    with open(path, errors="replace") as f:
        for line in f:
            try:
                o = json.loads(line)
            except ValueError:
                continue
            t = o.get("type")
            if not info["cwd"] and o.get("cwd"):
                info["cwd"] = o["cwd"]
            ts = o.get("timestamp")
            if ts:
                info["first"] = info["first"] or ts
                info["last"] = ts
            if t == "agent-name" or t == "custom-title":
                info["name"] = o.get("agentName") or o.get("customTitle") or info["name"]
            elif t == "ai-title":
                info["ai"] = o.get("aiTitle") or info["ai"]
            elif t in ("user", "assistant"):
                info["msgs"] += 1
                p = user_text(o)
                if p:
                    info["prompts"].append(p[:400])
    return info


def load():
    try:
        with open(CACHE) as f:
            cache = json.load(f)
    except (OSError, ValueError):
        cache = {}
    out, fresh = [], {}
    if os.path.isdir(ROOT):
        for proj in os.listdir(ROOT):
            d = os.path.join(ROOT, proj)
            if not os.path.isdir(d):
                continue
            for fn in os.listdir(d):
                if not fn.endswith(".jsonl"):
                    continue
                p = os.path.join(d, fn)
                st = os.stat(p)
                key = f"{st.st_mtime_ns}:{st.st_size}"
                c = cache.get(p)
                if c and c.get("key") == key:
                    info = c["info"]
                else:
                    info = parse(p)
                info["size"], info["mtime"] = st.st_size, st.st_mtime
                fresh[p] = {"key": key, "info": info}
                if info["msgs"]:
                    out.append(info)
    try:
        os.makedirs(os.path.dirname(CACHE), exist_ok=True)
        with open(CACHE, "w") as f:
            json.dump(fresh, f)
    except OSError:
        pass
    out.sort(key=lambda i: i["mtime"], reverse=True)
    return out


def title(i):
    return i["name"] or i["ai"] or (i["prompts"][0] if i["prompts"] else "(no prompt)")


def ago(ts):
    s = time.time() - ts
    for n, u in ((86400, "d"), (3600, "h"), (60, "m")):
        if s >= n:
            return f"{int(s // n)}{u} ago"
    return "now"


def short(p):
    h = os.path.expanduser("~")
    return "~" + p[len(h):] if p and p.startswith(h) else (p or "?")


def one_line(s):
    return " ".join(s.split())


def rows(sessions):
    for i in sessions:
        ctx = one_line(" | ".join(i["prompts"]))[:4000]
        yield "\t".join([
            i["id"],
            f"\033[33m{ago(i['mtime']):>8}\033[0m",
            f"\033[36m{short(i['cwd'])[-28:]:<28}\033[0m",
            f"\033[1m{one_line(title(i))[:70]}\033[0m",
            f"\033[2m{ctx}\033[0m",
        ])


def find(sid):
    for i in load():
        if i["id"] == sid:
            return i
    sys.exit(f"cs: no session {sid}")


def preview(sid):
    i = find(sid)
    loc = lambda t: datetime.fromisoformat(t.replace("Z", "+00:00")).astimezone().strftime("%Y-%m-%d %H:%M") if t else "?"
    print(f"\033[1m{one_line(title(i))}\033[0m")
    if i["ai"] and i["name"]:
        print(f"ai title: {i['ai']}")
    print(f"id:     {i['id']}\nfolder: {short(i['cwd'])}")
    print(f"time:   {loc(i['first'])} -> {loc(i['last'])}")
    print(f"size:   {i['size'] / 1024:.0f} KB, {i['msgs']} messages, {len(i['prompts'])} prompts\n")
    ps = i["prompts"]
    show = ps if len(ps) <= 14 else ps[:7] + ["…"] + ps[-6:]
    for p in show:
        print(f"\033[32m›\033[0m {p[:300]}")


def ask(msg):
    # separate read and write handles: a text-mode "r+" tty is not seekable
    with open("/dev/tty", "w") as out, open("/dev/tty") as inp:
        out.write(msg)
        out.flush()
        return inp.readline().strip()


def delete(sids, yes=False):
    try:
        by_id = {i["id"]: i for i in load()}
        picked = [by_id[s] for s in sids if s in by_id]
        if not picked:
            return
        recent = [i for i in picked if time.time() - i["mtime"] < 60]
        if not yes:
            if len(picked) == 1:
                i = picked[0]
                msg = f"\nDelete \033[1m{one_line(title(i))[:60]}\033[0m ({i['id'][:8]}, {short(i['cwd'])})? [y/N] "
            else:
                lines = "\n".join(f"  {i['id'][:8]}  {short(i['cwd'])[-28:]:<28}  {one_line(title(i))[:50]}" for i in picked)
                msg = f"\nDelete these {len(picked)} sessions?\n{lines}\n[y/N] "
            if ask(msg).lower() != "y":
                return
        if recent and ask(
                f"{len(recent)} of these was written in the last minute (maybe still open). Delete it too? [y/N] "
                if len(picked) > 1 else
                "Session was written in the last minute (maybe still open). Really delete? [y/N] ").lower() != "y":
            picked = [i for i in picked if i not in recent]
        errors = []
        for i in picked:
            try:
                os.remove(i["path"])
                side = i["path"][:-6]  # sibling folder with tool results / subagents
                if os.path.isdir(side):
                    shutil.rmtree(side)
            except OSError as e:
                errors.append(f"{i['id'][:8]}: {e}")
        if errors:
            raise RuntimeError("; ".join(errors))
    except (Exception, SystemExit) as e:
        # fzf redraws right after, so hold the error on screen
        try:
            ask(f"\n\033[31mDelete failed: {e}\033[0m\nPress enter to go back. ")
        except OSError:
            print(f"cs: delete failed: {e}", file=sys.stderr)


def resume(sid, fork=False):
    i = find(sid)
    cwd = i["cwd"] if i["cwd"] and os.path.isdir(i["cwd"]) else os.getcwd()
    os.chdir(cwd)
    args = ["claude", "--resume", sid] + (["--fork-session"] if fork else [])
    print(f"cd {short(cwd)} && {' '.join(args)}")
    os.execvp("claude", args)


def grep(text, sessions):
    hits = []
    for i in sessions:
        try:
            r = subprocess.run(["grep", "-qiF", "--", text, i["path"]])
        except OSError:
            continue
        if r.returncode == 0:
            hits.append(i)
    return hits


def clip():
    for cmd in ("pbcopy", "wl-copy", "xclip -selection clipboard", "xsel --clipboard --input"):
        if shutil.which(cmd.split()[0]):
            return cmd
    return "cat >/dev/null"


def main(argv):
    if argv[:1] == ["--rows"]:
        sessions = load()
        if len(argv) > 1 and argv[1] == "--here":
            sessions = [s for s in sessions if s["cwd"] == os.getcwd()]
        if len(argv) > 2 and argv[1] == "--grep":
            sessions = grep(argv[2], sessions)
        for r in rows(sessions):
            print(r)
        return
    if argv[:1] == ["--preview"]:
        return preview(argv[1])
    if argv[:1] == ["--delete"]:
        yes = argv[1:2] == ["--yes"]
        return delete(argv[2:] if yes else argv[1:], yes)
    if argv[:1] in (["-h"], ["--help"]):
        return print(__doc__.strip())

    mode, query, yes = [], "", False
    if argv[:1] == ["-y"]:
        yes, argv = True, argv[1:]
    if argv[:1] == ["-H"]:
        mode, argv = ["--here"], argv[1:]
    elif argv[:1] == ["-g"]:
        if len(argv) < 2:
            sys.exit("cs -g TEXT")
        mode, argv = ["--grep", argv[1]], argv[2:]
    if argv[:1] == ["-l"]:
        import re
        for r in rows(load()):
            r = r.split("\t", 1)[1]
            print(r if sys.stdout.isatty() else re.sub(r"\033\[[0-9;]*m", "", r))
        return
    query = " ".join(argv)

    if not shutil.which("fzf"):
        sys.exit("cs: needs fzf (brew install fzf)")
    q = lambda s: "'" + s.replace("'", "'\\''") + "'"
    lister = " ".join(q(x) for x in [sys.executable, SELF, "--rows", *mode])
    me = f"{q(sys.executable)} {q(SELF)}"
    # space selects when the search box is empty, otherwise it types a space (space = AND in the search)
    space = 'transform:[ -z "$FZF_QUERY" ] && echo toggle+down || echo "put( )"'
    data = subprocess.run(["sh", "-c", lister], capture_output=True, text=True).stdout
    if not data.strip():
        sys.exit("cs: no sessions found")
    r = subprocess.run([
        "fzf", "--ansi", "--exact", "--delimiter", "\t", "--with-nth", "2..", "--no-hscroll",
        "--layout", "reverse", "--height", "100%", "--query", query,
        "--prompt", "session> ", "--info", "inline-right",
        "--header", "enter resume · ctrl-f fork · tab/space select · ctrl-d delete · ctrl-y copy id · ctrl-/ preview",
        "--preview", f"{me} --preview {{1}}", "--preview-window", "down,45%,wrap",
        "--multi", "--bind", f"space:{space}",
        "--bind", f"ctrl-d:execute({me} --delete{' --yes' if yes else ''} {{+1}})+clear-selection+reload({lister})",
        "--bind", f"ctrl-y:execute-silent(printf %s {{1}} | {clip()})",
        "--bind", "ctrl-/:toggle-preview",
        "--expect", "ctrl-f",
    ], input=data, capture_output=False, stdout=subprocess.PIPE, text=True)
    out = r.stdout.splitlines()
    if r.returncode != 0 or len(out) < 2:
        return
    resume(out[1].split("\t", 1)[0], fork=(out[0] == "ctrl-f"))


if __name__ == "__main__":
    main(sys.argv[1:])
