# ProjectsManager

A Windows desktop app for developers with many local repositories. It shows all your projects in one place, with their git state, notes and Claude Code sessions, and opens them in Visual Studio, VS Code, a terminal or Claude Code with one click.

Built with [Avalonia](https://avaloniaui.net/) 12 and .NET 11. The note editor is [Milkdown](https://milkdown.dev/) running in WebView2.

![All projects, light theme](docs/screenshots/home-light.png)

## Features

- **All projects at a glance.** Every repository under your root folders, grouped by customer (the first folder level: `D:\Projects\Acme\Webshop` belongs to `Acme`). Each card shows the branch, commits behind and ahead, uncommitted changes, the version, notes and Claude sessions. Background fetch keeps it current.
- **One-click launch.** Visual Studio (`.slnx`/`.sln`), VS Code (`.code-workspace` or the folder), Explorer, Windows Terminal and Claude Code.
- **Never build on old code.** A banner appears when the branch is behind its remote, with *See incoming* and *Pull now*. The tray icon gets an amber dot when any project falls behind.
- **Notes per project.** A WYSIWYG markdown editor with autosave, search, pasted images and `Readme.md` first. Notes live in a folder of plain `.md` files outside the repository, so they're yours. On a feature branch you also get private branch notes.
- **Git tab.** Fetch, fast-forward pull, incoming commits, branches, checkout and new branch.
- **Claude Code sessions.** Recent sessions for the project with their titles and last prompts; resume one, continue the last or start a new one in a terminal. Can be turned off in Settings.
- **Run scripts.** Define scripts per project, run them in a terminal tab or inside the app with live output, and pin them as buttons. Suggestions are picked up from `dotnet-tools.json`, AppHost and DbUpdate projects, and npm scripts.
- **Versions and releases.** Reads versions from git tags (`v1.2.0`), `package.json` and `Directory.Build.props`, warns about mismatches, and has a release wizard: draft the notes, bump the version files, commit and tag. Branches keep their release notes in their own file, so they never conflict.
- **Archive and restore.** Zip a project you no longer work on to `{Customer}.{Project}.zip` in an archive folder (`_Archive` in your first root by default) and delete the folder. Rebuildable folders (`node_modules`, `bin`, `obj`, `.vs`, …) are left out unless git tracks files in them; `.git` and untracked files are kept. The zip is read back before anything is deleted. Restore it from the home screen or with Ctrl+P.
- **Ctrl+P command palette.** Go to a project, pull, open in any tool, run a script or switch tabs by typing a few letters (`pull web`, `code plan`).
- **Light and dark themes**, a tray icon, a global hotkey (Ctrl+Alt+P) and start with Windows.

## Screenshots

| | |
| --- | --- |
| ![Notes](docs/screenshots/notes-dark.png) | ![Release](docs/screenshots/release-dark.png) |
| **Notes** with the markdown editor, and a warning when the branch is behind | **Release**: version, branch compared to main, the branch's release notes |
| ![Scripts](docs/screenshots/scripts-dark.png) | ![Claude Code sessions](docs/screenshots/claude-dark.png) |
| **Scripts**, pinned in the header, in a terminal or in the app | **Claude Code sessions** for the project |
| ![Command palette](docs/screenshots/palette-dark.png) | ![All projects, dark theme](docs/screenshots/home-dark.png) |
| **Ctrl+P** command palette | **All projects** in the dark theme |

The screenshots use made-up demo projects.

## Requirements

- Windows 10 or 11 with the WebView2 runtime (included in Windows 11)
- [.NET 11 SDK](https://dotnet.microsoft.com/download) to build
- Git on the `PATH`
- Optional: Windows Terminal, VS Code, Visual Studio, [Claude Code](https://claude.com/claude-code)

## Download

Get the latest build from [Releases](https://github.com/lieven121/ProjectsManager/releases/latest):

- [ProjectsManager-win-x64.msi](https://github.com/lieven121/ProjectsManager/releases/latest/download/ProjectsManager-win-x64.msi): installer. Installs for the current user (no admin rights) into `%LOCALAPPDATA%\Programs\ProjectsManager` with a Start menu shortcut; a newer MSI upgrades in place and closes the running app first.
- [ProjectsManager-win-x64.zip](https://github.com/lieven121/ProjectsManager/releases/latest/download/ProjectsManager-win-x64.zip): unzip anywhere and run `ProjectsManager.exe`. Includes .NET.
- [ProjectsManager-win-x64-framework-dependent.zip](https://github.com/lieven121/ProjectsManager/releases/latest/download/ProjectsManager-win-x64-framework-dependent.zip): smaller, needs the [.NET 11 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/11.0).

Each pushed version tag is built, tested and published by GitHub Actions (`.github/workflows/ci.yml`).

## Build and run

```powershell
git clone https://github.com/lieven121/ProjectsManager.git
cd ProjectsManager
dotnet run --project src/ProjectsManager
dotnet test
```

On first start, open **Settings** and add the folders that hold your projects, and choose a notes folder.

### Install

`scripts\release.ps1` publishes a Release build and installs it for the current user in `%LOCALAPPDATA%\Programs\ProjectsManager`, with a Start menu shortcut:

```powershell
.\scripts\release.ps1 -Bump none     # install the current version
.\scripts\release.ps1                # bump the patch version, test, publish, commit + tag, install
.\scripts\release.ps1 -Bump minor    # or major, or -Version 1.0.0
.\scripts\release.ps1 -Bump minor -Push   # also push the commit and tag: GitHub Actions publishes the download
```

The script shows its plan and asks before it starts. It:

1. bumps `<Version>` in `Directory.Build.props`;
2. runs the tests (`-SkipTests` to skip; `-BuildEditor` rebuilds the editor bundle first);
3. publishes to `artifacts\publish\v<version>` (needs .NET installed; `-SelfContained` includes it);
4. commits the bump and tags `v<version>`, and pushes both with `-Push`. It stops if there are uncommitted changes (`-NoGit` skips this step);
5. closes the installed app with `ProjectsManager.exe --quit` (it saves first), copies the new build, updates the Start menu shortcut and the "start with Windows" entry, and starts the app (`-NoLaunch`, `-NoInstall`).

If a step fails before the commit, the version file is put back. Settings and notes are stored elsewhere, so reinstalling keeps them.

### Build an installer

`installer/` builds a per-user MSI with [WiX](https://wixtoolset.org/) 5 from a self-contained publish (CI does this for every version tag):

```powershell
dotnet publish src/ProjectsManager/ProjectsManager.csproj -c Release -r win-x64 --self-contained true -o artifacts/msi-input
dotnet build installer/ProjectsManager.Installer.wixproj -c Release -o artifacts/msi
```

### Editor

The built editor bundle in `src/ProjectsManager/EditorAssets/` is committed, so building the app doesn't need Node. To change the editor:

```powershell
cd editor-src
npm install
node node_modules/vite/bin/vite.js build   # writes editor.js and editor.css into src/ProjectsManager/EditorAssets
```

## Where things live

| What | Where |
| --- | --- |
| Settings | `%APPDATA%\ProjectsManager\settings.json` (or the file in `PROJECTSMANAGER_SETTINGS`) |
| Notes | `<notes folder>\{Customer}.{Project}\`, or a folder you choose per project |
| Private branch notes | `<notes folder>\{Customer}.{Project}\branches\<branch>.md` |
| Claude Code sessions | `%USERPROFILE%\.claude\projects` (or `CLAUDE_CONFIG_DIR\projects`), read only |
| WebView2 data | `%LOCALAPPDATA%\ProjectsManager\WebView2` |

## Project file: `.projectsmanager.json`

Optional, in the project root, for settings and scripts that travel with the repository. `.projectsmanager.local.json` next to it overrides it per field and is for you only: the app adds it to `.git/info/exclude`.

```jsonc
{
  "scripts": [
    { "name": "Run locally", "command": "dotnet run --project src/Webshop.AppHost", "output": "terminal", "pinned": true },
    { "name": "Generate API client", "command": "dotnet tool run nswag run", "cwd": "src/Webshop.Api", "output": "app" },
    { "name": "DB update", "command": "dotnet run", "cwd": "src/Webshop.DbUpdate", "output": "terminal", "confirm": true }
  ],
  "version": {                      // or false to hide the Release tab
    "tagPrefix": "v",               // inferred from existing tags when left out
    "mainBranch": "main",           // main or master is detected
    "files": ["src/Webshop.Client/package.json"],
    "releaseNotes": { "folder": "ReleaseNotes", "fileName": "v{version}.md", "unreleased": "unreleased" }
  },
  "notesPath": null,                // notes folder for this project (your app setting wins)
  "customer": null
}
```

- `output`: `terminal` opens a Windows Terminal tab in the folder; `app` runs it inside the app with live output and a Stop button.
- `confirm`: ask before running (for scripts that change databases or files).
- `pinned`: show as a button in the project header.

## Versioning workflow

The Release tab supports this workflow:

1. A release is an annotated tag `vX.Y.Z` on the main branch. The tag is the source of truth.
2. Feature branches don't touch version numbers. Each branch writes what it changes for users in `ReleaseNotes/unreleased/<branch>.md`, a file only that branch edits, so merges don't conflict.
3. The app shows where a branch stands: `v1.2.0 +5` (commits since the tag), plus its commits and changed files compared to main.
4. To release, switch to the main branch and use **Release → Draft release notes**. The draft combines the branch fragments, `open.md` and the commit subjects. You edit it, then **Commit and tag** writes `ReleaseNotes/v1.3.0.md`, bumps the version files, removes the merged fragments, commits and tags. **Push with tags** is a separate step; the Release tab offers it whenever commits or version tags aren't on the remote yet, and the Git tab has a Push button.
5. For test builds, use prerelease tags (`v1.3.0-rc.1`). For hotfixes, branch from the tag and release from there.

## Code layout

- `src/ProjectsManager.Core`: scanning, notes, git (through the `git` command), Claude session parsing, scripts, versions and releases. No UI; covered by tests.
- `src/ProjectsManager`: the Avalonia app (views, view models, tray, hotkey, command palette, the WebView editor host).
- `editor-src`: the Milkdown editor page and its bridge to the app (`src/main.js`).
- `tests/ProjectsManager.Tests`: xUnit tests, including end-to-end git and release tests against temporary repositories.

For a side-by-side test run, set `PROJECTSMANAGER_SETTINGS` to another settings file; the WebView2 data then goes next to it.

## License

[MIT](LICENSE)

ProjectsManager is an independent project. It is not affiliated with or endorsed by Anthropic or Microsoft; Claude Code, Visual Studio and VS Code are their respective trademarks.
