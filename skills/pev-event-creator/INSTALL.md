# Installing `pev-event-creator`

The skill is a folder with `SKILL.md`, `references/`, and `scripts/install.py`. Any agent platform that supports folder-based skills (Claude Code, Codex-style skill folders, or a custom skills directory) can install it. The skill targets **PEV v3.0.0 LTS** and is bundled with the v3.0.0 LTS Studio ZIP.

## For a human or an agent

1. Locate this folder in the repository (`skills/pev-event-creator/`) or inside an extracted PEV Studio package from the v3.0.0 LTS Release (`PEV.Studio/skills/pev-event-creator/`).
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

## Local host enum catalog (only needed for `Enum:` parameters)

No host enum catalog ships with the repository or Studio. `Enum:<Name>` static validation needs a catalog generated from your own legal ADOFAI installation using the generator source shipped in both the repository (`tools/HostEnumCatalog/`) and extracted Studio ZIP (`PEV.Studio/tools/HostEnumCatalog/`, zero game data included):

```powershell
dotnet run --project tools/HostEnumCatalog/HostEnumCatalog.csproj -c Release -- `
  "<your ADOFAI install>\A Dance of Fire and Ice_Data\Managed" `
  "$env:LOCALAPPDATA\PEV\host-enums-r152.json"
$env:PEV_HOST_ENUMS_PATH = "$env:LOCALAPPDATA\PEV\host-enums-r152.json"
```

(From an extracted `PEV.Studio/` folder, run the same command — it has `tools/HostEnumCatalog/HostEnumCatalog.csproj` right inside.) Write the catalog outside the repository and never add it to a package. Without a catalog, `Enum:` validation fails closed while non-Enum checks still run. `tools/pack_event.py --host-enums <path>` accepts the same local file. See the repository's `docs/HOST-ENUM-CATALOG.md` for resolution rules; a Studio package ships `AI-EVENT-SPEC.md` with the same local-catalog rule and the zero-data generator source, never the generated catalog document.

## Verify

Start a new agent session, ask it to load `pev-event-creator`, and say what event you want. It should answer in your language and begin the grilling interview before writing files. It must not attempt or request script simulation (LTS Studio/MCP has no `simulate_script`, no Node `vm` tool and no opt-in environment variable), must not claim unverified runtime behavior, and must use PEV Studio/MCP or documented fallback validation before building. Trust is local SHA-256 TOFU over `runtime/**/*.dll` only; it does not cover scripts/assets/authors, and revocation fully applies on the next load/restart.
