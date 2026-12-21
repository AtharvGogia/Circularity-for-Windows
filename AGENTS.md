# Agent rules for Circularity

These rules apply to any AI coding agent helping with a contribution to Circularity.

Start by reading [CONTRIBUTING.md](CONTRIBUTING.md) before making changes—especially the rules on
allowed AI models and what is out of scope (UI overhauls, architecture overhauls, and support for
additional platforms).

## Allowed models and GPT design-only rule

AI help is welcome when it follows the rules in [CONTRIBUTING.md](CONTRIBUTING.md#ai-assisted-contributions).
Do not generate code for this repo with any of these models:

- GPT-6.0 in any variant (such as GPT-6.0 Astra or GPT-6.0 Sol) or lower. GPT-6.1 and later are fine
- Gemini 3.8 Flash or lower
- any Muse model except Muse Wonder Full
- Claude Opus 5 or lower

In addition, GPT models are **design-only** in this repo: mockups, design directions, rendered
images, and visual critiques—never code changes (including tests, build scripts, or XAML). Write
design outputs as HTML/SVG/PNG mockups outside the repo source, and leave code implementation to
another allowed agent or a human contributor.

If you are working on a PR, remind the contributor to list the model(s) used in the PR description
and to review and test everything before submitting.

## Build and test commands

Circularity is a C#/.NET 10 WPF tray app on Windows, with two Cloudflare Workers under `server/`.

- **Build the app** (fix every warning):
  ```powershell
  dotnet build src\Circularity\Circularity.csproj -c Debug -nologo
  ```
- **Run unit tests:**
  ```powershell
  dotnet test src\Circularity.UnitTests -nologo
  ```
- **Run smoke tests** (`src\EngineSmokeTest` is a console app, not a test project, so `dotnet test`
  does not run it; it needs qpdf and FFmpeg):
  ```powershell
  powershell -ExecutionPolicy Bypass -File build/qpdf/get-qpdf.ps1
  $env:FFMPEG_PATH = (Get-Command ffmpeg.exe).Source
  dotnet run --project src/EngineSmokeTest
  ```
  In CI (`.github/workflows/ci.yml`), the solution is built in `Release` first, FFmpeg is installed
  with `choco install ffmpeg --no-progress -y`, and the smoke tests run with
  `dotnet run --project src/EngineSmokeTest --no-build --configuration Release`.
- **Check formatting:**
  ```powershell
  dotnet format src/Circularity.sln --verify-no-changes
  ```
- **Check the Cloudflare Workers** (`server/downloads` and `server/usage`, using Node 24 in CI):
  ```powershell
  cd server/downloads   # or server/usage
  npm ci
  npm run typecheck
  npm test --if-present
  ```
  `server/downloads` has unit tests (`node --test test/*.test.ts`); `server/usage` does not have a
  `test` script yet.

## Branching, PRs, and CI

- `main` is protected. Work on a branch or fork and open a pull request to `main`.
- The `ci-ok` check must be green before merging. It waits for every CI job: the app build and unit
  tests, the smoke tests, the format check, and both Workers' typecheck and tests.
- Add new CI jobs to `ci-ok`'s `needs` list in `.github/workflows/ci.yml` rather than changing
  branch protection rules.
- Merges are squash-only, and only the maintainer merges. There is no auto-merge.
- Never push to `main` directly, and never force-push to someone else's branch.
- Keep the PR mergeable. If it conflicts with `main`, rebase or merge `main` into the branch to
  clear the `needs-rebase` label.

## No AI credit lines

Do not add AI credit lines such as `Co-Authored-By: <AI>` or "Generated with …" to commit messages,
PR titles, PR bodies, or code comments.

## Releases (maintainer-only)

Contributors must **not** change release assets, version numbers, `bucket/` or winget manifests
unless explicitly asked by the maintainer.

- **Fixed asset names:** keep the main release assets named exactly `CircularitySetup-x.y.z.exe`
  and `Circularity-x.y.z-portable.zip`. The download gateway in `server/downloads` only serves those
  two names.
- **winget copy:** downloads from the website, Scoop, and the updater go through the gateway in
  `server/downloads`. winget cannot (its validation flags redirect URLs), so every release also
  attaches `winget-CircularitySetup-x.y.z.exe`, a byte-for-byte copy of the installer with the same
  SHA256.
- The winget manifest's `InstallerUrl` must be that `winget-` file's direct GitHub release URL,
  never a gateway or `latest` URL. GitHub's download count for it is the winget count.
- Its name must not start with `CircularitySetup-`, or the updater in 0.7.0 and older downloads it.
- Make sure the updater and the site ignore the `winget-` file.
- Ask before opening or changing a `winget-pkgs` PR.
