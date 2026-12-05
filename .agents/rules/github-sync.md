---
trigger: always_on
description: Periodically commit and push verified changes in Show All Batteries to GitHub, and maintain clean public releases.
---

# Periodic GitHub Sync Policy

This repository (`blarblarblar/show-all-batteries`) is **public**. Keep GitHub regularly synced with local development rather than letting multiple features accumulate unpushed.

## When to Commit & Push
- **After every completed feature, UI change, or bug fix:** Once the change is verified (Release build + E2E performance test suite passing), commit with a clear, descriptive message and push to `origin/main` (or ask the user briefly if they want to batch one more immediate tweak first).
- **End-of-session checkpoint:** Before finishing a session with uncommitted, working changes, check `git status` and offer to commit and push them to `origin/main`.
- **Versioned Releases (`vX.Y.Z`):** When a milestone of user-facing improvements is ready (or when the user asks to release), bump `<Version>`, `<AssemblyVersion>`, and `<FileVersion>` in `ShowAllBatteries.csproj`, update `CHANGELOG.md` and `README.md`, publish and zip the self-contained `win-x64` executable (`ShowAllBatteries-vX.Y.Z-win-x64.zip`), create an annotated git tag `vX.Y.Z`, and publish a GitHub Release via `gh release create` with release notes and the zip's SHA-256 checksum.

## Pre-Push Checklist (Public Repository)
1. **Verify build & tests:** Run `dotnet build ShowAllBatteries.csproj -c Release -p:RunPerfTests=true` and confirm 0 warnings/errors and all E2E performance gates pass.
2. **Privacy & hygiene check:** Ensure no personal names, local machine/UNC paths (`C:\Users\...`, `\\<server>\<share>\...`), credentials, or diagnostic dumps are staged.
3. **Clean working tree:** Confirm `bin/`, `obj/`, `publish/`, and `release-artifacts/` remain ignored by `.gitignore`.
4. **Docs up to date:** Update `README.md` and `CHANGELOG.md` whenever user-facing features, settings, CLI flags, or test gates change.

## Tooling Note (Windows)
- If `git` or `gh` is not on the current shell `PATH`, check `%LOCALAPPDATA%\Programs\MinGit\cmd` and `%LOCALAPPDATA%\Programs\gh\bin` and prepend them to `$env:PATH`.
- If this workspace lives on a UNC network share and Git reports dubious ownership, register the repo directory via `git config --global --add safe.directory ...`.
