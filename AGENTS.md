# Agent rules for Circularity

These apply to every agent working in this repo (Claude, Codex/GPT, Gemini, OpenCode and any other).

## GPT is for design only
- GPT models (Codex `gpt-*`) do visual design only: mockups, design directions, rendered images,
  critiques of how something looks. Their output is HTML/SVG/PNG mockups in a scratch folder, never
  changes to this repo.
- GPT must not edit, write or refactor code in this repo, including tests, build scripts and XAML.
- Implementing a design is done by another agent (Gemini 4 Neon, or Claude directly) from the
  approved mockup.

See `CLAUDE.md` for the build, test and release rules.
