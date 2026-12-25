[Project root](../../README.md) > [Docs](../README.md) > [Contributing](index.md) > **Releasing**

# Releasing

The workflow [release.yml](../../.github/workflows/release.yml) builds, tests, packages, starts the packaged program once ([try-package.ps1](../../scripts/try-package.ps1)) and publishes. It runs on every push to `main` and `uat`.

| Branch | Version | People read | Published |
|---|---|---|---|
| `uat` | `0.0.1-pre.3` | 0.0.1 Pre 3 | At once, into one fixed pre-release with the tag `early-access`. |
| `main` | `0.0.1` | 0.0.1 Stable | As a new release `v0.0.1`, after the owner approves the job. |

0.0.1 is `<Version>` in [Directory.Build.props](../../Directory.Build.props), the next Stable release. Its three numbers stand for major changes, new features and fixes. 0.0.1 Pre 3 is the third trial on the way to it. The workflow counts from 1 for each `<Version>`, and a run that fails uses up no number.

Four things about these names cannot change freely, because installed programs compare versions:

- **"Stable" is never in the number.** Anything after a hyphen makes a version older than the same one without it: `0.0.1-stable` would come before `0.0.1`.
- **Another word than `pre` needs a higher `<Version>`.** With the same number the alphabet decides: `0.0.1-beta.1` is older than `0.0.1-pre.3`.
- **A lower `<Version>` reaches no program that has a higher one.** The numbers began again at 0.0.1 on 2026-12-25. A computer with an older trial (`2.0.0-uat.8` and before) needs Setup once.
- **The tag `early-access`** is from before the name Pre. Installed programs look for updates there.

## 1. Make a release

1. Merge work into `uat` by pull request. Each push publishes a Pre release.
2. When `uat` is good, merge it into `main` by pull request, with a merge commit.
3. The workflow builds and tests, then the publish job waits. Approve it on the run's page on GitHub.
4. After the release is out, raise `<Version>` on `uat`. Until then the workflow fails on `uat`, because that version is already released.
5. Only after the first Stable release: let the download links in both READMEs and in `site/` point to `releases/latest/download` instead of `releases/download/early-access`.

A push to `main` with a version that is already released publishes nothing. A newer push to `main` cancels the run before it, also one that waits for approval. On `uat` the newest push waits until the run before it has ended. An old run that is started again publishes nothing, and neither does a push that changes only `site/`, `docs/` or a README.

### Hotfix

1. Branch from `main`, fix, and raise `<Version>` to the next patch number.
2. Merge into `main` by pull request and approve the release.
3. Merge `main` back into `uat`. Keep the higher `<Version>`. If it is the one just released, raise it.

Programs that already run a higher Pre version do not take the hotfix release. They get the fix with the next release from `uat`.

## 2. What installed programs do

Only a packaged RevitAgent (Setup) updates itself. A build folder does not.

- **Two feeds.** Stable: `<repo>/releases/latest/download`. Pre: `<repo>/releases/download/early-access`. With *Pre versions* on (in *About*), the program takes the newer of the two.
- **Check.** The dashboard looks at start and once a day, half an hour later when that failed, and downloads what it finds. It is always the full package, about 82 MB.
- **Apply.** The download is installed when the dashboard closes, or at once with *Install and reopen*. It waits for a later close or start while another RevitAgent from the same folder is at work (a second dashboard, or a Shim that runs the gateway itself). A start by the Shim does not install it.
- **Never older.** A program is not taken back to an older version. After *Pre versions* is switched off, it keeps its version until the Stable one is newer. A download that is no longer offered is deleted.
- **Rescue.** If a start died before its first look for a newer release was over (the file `starting` is still in the data folder), the next start looks for one before anything else, and installs it. A running Pre version also looks in the Pre feed. A start by the Shim skips this.
- **Bridge renewal.** At its start, the dashboard replaces the Bridges that were installed from its own app folder and differ from the build that lies there now. A Revit without a Bridge stays without one. Revit loads the new Bridge at its next start.

## 3. A bad release

Publish a fix with a higher version. Deleting the bad release does not take back the programs that already have it.

- Pre: push the fix to `uat`. It gets the next number.
- Stable: make a hotfix (section 1).

## 4. One-time setup on GitHub

1. Create the branch `uat`.
2. Create the environment `release` with the owner as **required reviewer**. The workflow refuses to publish a Stable release without one.
3. Do **not** switch on immutable releases: the files of the Pre release are replaced each time.
4. Protect the branches `main` and `uat`, and the tags `v*` against change and deletion. The workflow must still be able to create the tags.
5. Give an AI agent an account **without write access**: it works in a fork and opens pull requests. The approval stops mistakes, not an account with write access, because that one can change the workflow on any branch and publish without it.
6. GitHub Pages takes its source from **GitHub Actions**, and the environment `github-pages` allows the branch `uat`.

## 5. The user guide

[pages.yml](../../.github/workflows/pages.yml) publishes the folder [site/](../../site/) at <https://khuongvnn-dev.github.io/RevitAgent/> with every push to `uat` that changes it. The pages are plain HTML in Vietnamese (`site/index.html`) and English (`site/en/index.html`): change both. Names of buttons and pages must be the ones in the program.

## 6. Try an update on your own computer

You need what [package-release.ps1](../../scripts/package-release.ps1) lists: the .NET 10 and .NET 8 SDKs, the .NET Framework 4.8 targeting pack and `vpk` 1.2.161.

1. Package a version into a folder with the layout of the feeds:

   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\package-release.ps1 -Version 0.0.1-pre.1 -OutDir C:\feed\download\early-access
   ```

2. Unzip `RevitAgentApp-win-Portable.zip` from there into an empty folder. That copy updates itself like an installed one and leaves the Start menu and an installed RevitAgent alone, with one exception: its update makes the entry in Windows' list of apps point to that copy. If this computer has RevitAgent installed, run its Setup again (*Repair*) afterwards. The workflow does not publish the ZIP.
3. Package a higher version into the same folder. For the Stable feed use `C:\feed\latest\download`.
4. Serve `C:\feed` with any static web server.
5. In one PowerShell window, set `$env:REVITAGENT_UPDATE_FEED` (the address of that server) and `$env:REVITAGENT_HOME` (an empty data folder), then start `current\RevitAgent.Host.exe` from the unzipped copy. It runs beside your usual dashboard, with settings and a pipe of its own.

Do not install the Bridge from that copy: the Revit add-in folder is shared.

## 7. Code signing

The installer is not code signed yet. Windows may warn when somebody runs it.
