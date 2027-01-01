# Security Policy

PEV is an in-process Unity/ADOFAI mod ecosystem. Native `.event` packages and `PEV.Studio` run code with the user's local privileges, so security reports are taken seriously.

## Supported versions

There is currently **no released LTS version**. The 2026-12-31 `v3.0.0` release was withdrawn. `v3.0.0-rc.1` is a historical pre-release only; fixes are being prepared for a future `3.0.0`.

## Reporting a vulnerability

- **GitHub private vulnerability reporting is enabled for this repository.**
- Prefer **GitHub private vulnerability reporting** on the repository (`Security` → `Report a vulnerability`).
- If that is unavailable, open a minimal public issue asking the maintainer to provide a private channel — do not include exploit details, private files or keys in the issue.
- Include affected commit/tag, reproduction steps and impact where possible. Do not test against another person's game installs or charts.

## Known limits (not vulnerabilities by themselves)

- The opt-in `simulate_script` path is in-process Node `vm`; it is disabled by default because `vm` is not a security boundary. Use it only for self-authored or audited scripts with `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION=1`.
- `Native` event access deliberately exposes ADOFAI/Unity game types; it is version-bound and outside the permanent compatibility promise.
- Native `.event` packages require user trust. Trust is currently a local SHA-256 fingerprint grant; see the audit for its limits.
