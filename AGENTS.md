# Agent rules for Circularity

These apply to every agent working in this repo (Claude, Codex/GPT, Gemini, OpenCode and any other).

## GPT is for design only
- GPT models (Codex `gpt-*`) do visual design only: mockups, design directions, rendered images,
  critiques of how something looks. Their output is HTML/SVG/PNG mockups in a scratch folder, never
  changes to this repo.
- GPT must not edit, write or refactor code in this repo, including tests, build scripts and XAML.
- Implementing a design is done by another agent (Gemini 4 Neon, or Claude directly) from the
  approved mockup.

## Releases: winget gets its own file
- Downloads are counted by the gateway in `server/downloads`; the website, Scoop and the updater go
  through it. winget can't (its validation flags redirect URLs), so every release also attaches
  `winget-CircularitySetup-x.y.z.exe`, a byte-for-byte copy of the installer with the same SHA256.
- The winget manifest's `InstallerUrl` is that `winget-` file's direct GitHub release URL, never
  a gateway or `latest` URL. GitHub's download count for it is the winget count.
- Its name must not start with `CircularitySetup-`, or the updater in 0.7.0 and older downloads it.
- Keep the other asset names exactly `CircularitySetup-x.y.z.exe` and
  `Circularity-x.y.z-portable.zip`, and make sure the updater and the site ignore the `winget-`
  file. Ask before opening or changing a winget-pkgs PR.

See `CLAUDE.md` for the build, test and full release rules.
