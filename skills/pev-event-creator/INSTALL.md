# Installing `pev-event-creator`

The skill is a folder with `SKILL.md`, `references/`, and `scripts/install.py`. Any agent platform that supports folder-based skills (Claude Code, Codex-style skill folders, or a custom skills directory) can install it.

## For a human or an agent

1. Locate this folder in the repository (`skills/pev-event-creator/`) or inside an extracted PEV Studio package (`PEV.Studio/skills/pev-event-creator/`).
2. Copy it into the agent's skills directory, for example:
   - Claude Code: `~/.claude/skills/pev-event-creator/`
   - Codex-style: `~/.codex/skills/pev-event-creator/`
   - Project-local: `.claude/skills/pev-event-creator/` or `.agents/skills/pev-event-creator/`
3. If your environment uses another directory, pass it via `--target`.

```powershell
python scripts/install.py --target "$HOME/.claude/skills"
# optional: python scripts/install.py --target <dir> --force
```

The script copies the whole skill folder (including references) to `<target>/pev-event-creator`, includes the project `LICENSE` (AGPLv3) from the repository/Studio root when present, and refuses to overwrite unless `--force` is given.

## Verify

Start a new agent session, ask it to load `pev-event-creator`, and say what event you want. It should answer in your language and begin the grilling interview before writing files. It must not run unsafe host simulation, must not request enabling `simulate_script` for untrusted code, and must use PEV Studio/MCP or documented fallback validation before building.
