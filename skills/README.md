# PEV Agent Skills

This directory contains installable agent skills for PEV v3.0.0 LTS. The first skill is **`pev-event-creator`**: a grilling-first workflow that interviews the user, selects the right PEV carrier/tier, then drives PEV Studio / MCP (or documented CLI fallbacks) to validate, build, localize, and deliver a `.event` package.

The skill reflects the LTS boundaries: Studio/MCP never executes package JavaScript (`simulate_script` does not exist; there is no Node `vm` script-simulation tool and no opt-in environment variable), `validate` is static, `simulate_graph` is a numeric graph preview, and runtime behavior must be confirmed in game. TrustGate is first-use SHA-256 TOFU over `runtime/**/*.dll` only. Static `Enum:` validation requires a user-generated local host enum catalog passed explicitly via `PEV_HOST_ENUMS_PATH` / `--host-enums`; none is bundled or committed.

## Install

Copy the skill folder into your agent's skills directory (for example `~/.claude/skills/`, `~/.codex/skills/`, or your platform's configured skills folder):

```powershell
python skills/pev-event-creator/scripts/install.py --target "$HOME/.claude/skills"
```

or, from a built Studio package:

```powershell
python PEV.Studio/skills/pev-event-creator/scripts/install.py --target "<your-skills-dir>"
```

See [`pev-event-creator/INSTALL.md`](./pev-event-creator/INSTALL.md). The four READMEs contain a short copy-paste prompt that asks an agent to install and use this skill; all technical detail lives inside the skill and its references.

The skill is part of this AGPLv3 project; `install.py` copies the project `LICENSE` alongside the installed skill.
