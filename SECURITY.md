# Security Policy

PEV is an in-process Unity/ADOFAI mod ecosystem. Native `.event` packages and `PEV.Studio` run code with the user's local privileges, so security reports are taken seriously.

## Supported versions

There is currently **no supported 3.x LTS release**. The 2026-12-31 `v3.0.0` release was withdrawn and `v3.0.0-rc.1` is a historical pre-release only; fixes are being prepared for a future `3.0.0`.

GitHub's `Latest` pointer still names the historical `lts-2.1.0` release. Its Studio bundle predates the `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION` gate and still exposes `simulate_script` as an always-available, read-only-labelled Node `vm` execution path. It is **not a supported or security-recommended build**; the same applies to `v3.0.0-rc.1`. The current candidate fixes the default gate and prompts, but the old public assets have not yet been replaced, withdrawn, or covered by a published advisory — see `docs/KNOWN-ISSUES.md`.

## Reporting a vulnerability

- **GitHub private vulnerability reporting is enabled for this repository.**
- Prefer **GitHub private vulnerability reporting** on the repository (`Security` → `Report a vulnerability`).
- If that is unavailable, open a minimal public issue asking the maintainer to provide a private channel — do not include exploit details, private files or keys in the issue.
- Include affected commit/tag, reproduction steps and impact where possible. Do not test against another person's game installs or charts.

## Known limits (not vulnerabilities by themselves)

- The opt-in `simulate_script` path is in-process Node `vm`; it is disabled by default because `vm` is not a security boundary. Use it only for self-authored or audited scripts with `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION=1`.
- Native module export runs in a read-only `scope.export-only` context exposed through `ICoreServices.HasCapability`; manifests must not list that capability, and normal runtime scopes do not advertise it.
- `Native` event access deliberately exposes ADOFAI/Unity game types; it is version-bound and outside the permanent compatibility promise.
- Native `.event` packages require user trust. Trust is currently a local SHA-256 grant over the `runtime/**/*.dll` byte set only; it does not cover scripts, assets, manifest entry declarations or the package as a whole, and revocation does not stop already-loaded modules until reload/restart. See the audit and `docs/KNOWN-ISSUES.md`.
