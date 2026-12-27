# GM Studio

A local web app for running a tabletop campaign. It keeps track of your story threads, and of which facts your players have actually seen. It helps you prepare a session, run it at the table and debrief afterwards. Claude can help at each step, but only you decide what becomes canon.

It runs on your own PC. Each campaign is a folder of plain text files with its own Git repository. How it works, and why, is in [DESIGN.md](DESIGN.md).

## Set up a Windows PC

### 1. Install what it needs

Open PowerShell and run these one at a time:

```powershell
winget install -e --id Git.Git
```

```powershell
winget install -e --id Microsoft.DotNet.SDK.10
```

```powershell
winget install -e --id Anthropic.ClaudeCode
```

Then close PowerShell and open it again, so it finds the new programs.

### 2. Tell Git who you are

Git puts a name and email on everything you save, and syncing doesn't work without them. **Anyone who can see a campaign's repository can see both.** To keep your own email out of it, use the private address GitHub gives you, under **Settings > Emails** on GitHub.

```powershell
git config --global user.name "YOUR-GITHUB-NAME"
```

```powershell
git config --global user.email "YOUR-GITHUB-EMAIL"
```

### 3. Sign in to Claude Code

The chat in the app uses Claude Code and its sign-in. You need a paid Claude plan or an Anthropic Console account.

```powershell
claude
```

Follow the steps to sign in, then type `/exit`. Everything except the chat and Claude's suggestions works without this.

### 4. Get GM Studio

Run this in the folder where you want GM Studio to live:

```powershell
git clone https://github.com/Lightheart54/gm-studio.git
```

```powershell
cd gm-studio
```

### 5. Start it

From the `gm-studio` folder:

```powershell
dotnet run --project app
```

The first start takes a little longer. When it says `Now listening on`, open http://localhost:5210. Press Ctrl+C in PowerShell to stop it.

## Make a campaign

On the first page, choose **New campaign** and give it a name. Or choose **Try the example** for a copy of [*The Empty Ferry*](https://github.com/Lightheart54/gm-studio-example), a small made-up campaign with two sessions played and a third ready to run. Its README lists what to look at. The copy is yours, so change anything you like.

A new campaign is a folder in `library`. It is saved on this PC, and on GitHub too if you want.

### Keep it on GitHub

1. On the first page, choose **Connect GitHub**. The app shows a code. Enter it on the GitHub page it opens. GitHub calls the app [fractal-stories](https://github.com/apps/fractal-stories). Only enter a code that GM Studio is showing you right now.
2. The first time, also choose which repositories GM Studio may use. It can always use the ones it makes, so you don't have to add any others.
3. When you make a campaign, leave **Keep a private copy on GitHub** ticked. For a campaign that is only on this PC, open **On this PC** in the top bar and choose **Put this on GitHub**.

The app only makes private repositories, and never deletes one. **Disconnect** removes the sign-in from this PC. To take GM Studio's access away completely, use [your GitHub settings](https://github.com/settings/installations).

### Sync

The top bar shows whether there's anything to sync. Open it to see what has changed. Choose a change to compare it with the version before, and undo it if you don't want it. Then choose **Sync**. That saves a snapshot, brings in what's new on GitHub and sends your changes there. Chats stay on your PC.

### Try things without changing anything

```powershell
dotnet run --project app --launch-profile example
```

This opens a throwaway copy of the example at http://localhost:5211. Each start is a fresh copy. It needs the example in `library/gm-studio-example`:

```powershell
git clone https://github.com/Lightheart54/gm-studio-example.git library/gm-studio-example
```

## Add a campaign you already have

Clone its repository into `library`, in a folder of its own:

```powershell
git clone https://github.com/YOUR-GITHUB-NAME/YOUR-CAMPAIGN.git library/YOUR-CAMPAIGN
```

GM Studio's own repository ignores everything in `library`, so your campaigns never end up in it.

## Tables, items and stat blocks

An entry can be Markdown, HTML, plain text or a mix. A table looks like this:

```markdown
| d4 | Find |
|:-:|:--|
| 1 | A rope |
| 2 | Muddy boots |
```

For a stat block, put Markdown between these two lines, with an empty line after the first and before the last:

```markdown
<div class="stat-block">

### Marsh Hound
**Armor Class** 13

</div>
```

Use `item-card` instead for an item, or `read-aloud` for text to read out. Scripts, page styles and pictures from the internet are left out, so it is safe to open a campaign someone shared with you.

## Update

Stop the app, then run these from the `gm-studio` folder and start it again:

```powershell
git pull
```

```powershell
winget upgrade -e --id Anthropic.ClaudeCode
```

## Run the tests

```powershell
dotnet test tests
```

Three of them use the example campaign, and are skipped when it isn't in `library/gm-studio-example`.

## Safety

- The app has no sign-in. It answers only to this PC, so don't open its port to your network or the internet: a campaign holds GM secrets.
- The chat runs the Claude Code on your PC with your own sign-in, and uses your own plan or API credit. It is given no tools, so it can't run commands or read and change files.
- Only run a copy of this app from someone you trust. A changed copy can do anything your account on this PC can.
- Found a security problem? Use **Security > Report a vulnerability** on GitHub instead of an issue, so it can be fixed before others see it.

## If something doesn't work

| What you see | What to do |
|:--|:--|
| Claude Code was not found | Do step 3. If `claude` works in PowerShell, restart the app from a new PowerShell window. |
| The GitHub sign-in has ended | Choose **Connect GitHub** on the first page again. |
| GitHub didn't accept this PC's sign-in | This is a campaign you cloned yourself, which uses Git's own sign-in. Run `git push` in the campaign's folder once. |
| Git asks who you are | Do step 2. |
| The address is already in use | GM Studio is already running in another window. |
| A campaign you added isn't in the list | Check that it is in `library`, with its `campaign.md` directly inside its own folder. |

## License

Copyright (C) 2026 Cullen Sarles. GM Studio is free software under the [GNU Affero General Public License, version 3](LICENSE). You can use, change and share it. If you share a changed version, or let others use one over a network, you have to offer them its source under the same license. It comes with no warranty. Your campaigns are yours, and the license doesn't cover them.
