[Project root](../../README.md) > [Docs](../README.md) > [Contributing](index.md) > **Releasing**

# Releasing

The workflow [release.yml](../../.github/workflows/release.yml) builds, tests, packages, starts the packaged program once ([try-package.ps1](../../scripts/try-package.ps1)) and publishes. It runs on every push to `main` and `uat`.

| Branch | Version | Published |
|---|---|---|
| `uat` | `<Version>-uat.<run number>` | At once, into one fixed pre-release with the tag `early-access`. |
| `main` | `<Version>` | As a new release `v<Version>`, after the owner approves the job. |

`<Version>` is the one in [Directory.Build.props](../../Directory.Build.props).

## 1. Make a release

1. Merge work into `uat` by pull request. Each push publishes an early-access release.
2. When `uat` is good, merge it into `main` by pull request, with a merge commit.
3. The workflow builds and tests, then the publish job waits. Approve it on the run's page on GitHub.
4. After the release is out, raise `<Version>` on `uat`. Until then the workflow fails on `uat`, because that version is already released.

A push to `main` with a version that is already released publishes nothing. A newer push to `main` cancels the run before it, also one that waits for approval. On `uat` the newest push waits until the run before it has ended.

### Hotfix

1. Branch from `main`, fix, and raise `<Version>` to the next patch number.
2. Merge into `main` by pull request and approve the release.
3. Merge `main` back into `uat`. Keep the higher `<Version>`. If it is the one just released, raise it.

Early-access users who already run a higher version do not take the hotfix release. They get the fix with the next release from `uat`.

## 2. What installed programs do

Only a packaged RevitAgent (Setup) updates itself. A build folder does not.

- **Two feeds.** Official: `<repo>/releases/latest/download`. Early access: `<repo>/releases/download/early-access`. With *Early access* on (in *About*), the program takes the newer of the two.
- **Check.** The dashboard looks at start and once a day, half an hour later when that failed, and downloads what it finds. It is always the full package, about 82 MB.
- **Apply.** The download is installed when the dashboard closes, or at once with *Install and reopen*. It waits for a later close or start while another RevitAgent from the same folder is at work (a second dashboard, or a Shim that runs the gateway itself). A start by the Shim does not install it.
- **Never older.** A program is not taken back to an older version. After *Early access* is switched off, it keeps its version until the official one is newer. A download that is no longer offered is deleted.
- **Rescue.** If a start died before its first look for a newer release was over (the file `starting` is still in the data folder), the next start looks for one before anything else, and installs it. A running early-access version also looks in the early-access feed. A start by the Shim skips this.
- **Bridge renewal.** At its start, the dashboard replaces the Bridges that were installed from its own app folder and differ from the build that lies there now. A Revit without a Bridge stays without one. Revit loads the new Bridge at its next start.

## 3. A bad release

Publish a fix with a higher version. Deleting the bad release does not take back the programs that already have it.

- Early access: push the fix to `uat`. The run number makes the version higher.
- Official: make a hotfix (section 1).

## 4. One-time setup on GitHub

1. Create the branch `uat`.
2. Create the environment `release` with the owner as **required reviewer**. The workflow refuses to publish an official release without one.
3. Do **not** switch on immutable releases: the files of the early-access release are replaced each time.
4. Protect the branches `main` and `uat`, and the tags `v*` against change and deletion. The workflow must still be able to create the tags.
5. Give an AI agent an account **without write access**: it works in a fork and opens pull requests. The approval stops mistakes, not an account with write access, because that one can change the workflow on any branch and publish without it.

## 5. Try an update on your own computer

You need what [package-release.ps1](../../scripts/package-release.ps1) lists: the .NET 10 and .NET 8 SDKs, the .NET Framework 4.8 targeting pack and `vpk` 1.2.161.

1. Package a version into a folder with the layout of the feeds:

   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\package-release.ps1 -Version 2.0.0-uat.1 -OutDir C:\feed\download\early-access
   ```

2. Unzip `RevitAgentApp-win-Portable.zip` from there into an empty folder. That copy updates itself like an installed one and leaves the Start menu and an installed RevitAgent alone. The workflow does not publish the ZIP.
3. Package a higher version into the same folder. For the official feed use `C:\feed\latest\download`.
4. Serve `C:\feed` with any static web server.
5. In one PowerShell window, set `$env:REVITAGENT_UPDATE_FEED` (the address of that server) and `$env:REVITAGENT_HOME` (an empty data folder), then start `current\RevitAgent.Host.exe` from the unzipped copy. It runs beside your usual dashboard, with settings and a pipe of its own.

Do not install the Bridge from that copy: the Revit add-in folder is shared.

## 6. Code signing

The installer is not code signed yet. Windows may warn when somebody runs it.
