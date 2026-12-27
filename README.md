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

### 5. Add a campaign

The app opens the campaigns it finds in the `library` folder. It can't create a new one yet, so start with the example below.

### 6. Start it

From the `gm-studio` folder:

```powershell
dotnet run --project app
```

The first start takes a little longer. When it says `Now listening on`, open http://localhost:5210. Press Ctrl+C in PowerShell to stop it.

## Add the example campaign

[*The Empty Ferry*](https://github.com/Lightheart54/gm-studio-example) is a small made-up campaign with two sessions played and a third ready to run. Its README lists what to look at.

**With your own copy on GitHub.** Choose this if you want Sync to work.

1. Open [gm-studio-example](https://github.com/Lightheart54/gm-studio-example) on GitHub, choose **Fork**, then **Create fork**. A fork of a public repository is public too, so don't put a real campaign's secrets in it.
2. From the `gm-studio` folder, clone your fork into `library`. Put your GitHub name in the address:

   ```powershell
   git clone https://github.com/YOUR-GITHUB-NAME/gm-studio-example.git library/gm-studio-example
   ```

3. Check that this PC can send to your fork. It may open a browser window to sign you in, and then says `Everything up-to-date`:

   ```powershell
   git -C library/gm-studio-example push
   ```

4. Start the app, or reload the page if it's running, and choose **The Empty Ferry**.

**Without a GitHub copy.** Clone `https://github.com/Lightheart54/gm-studio-example.git` in step 2 instead, and skip steps 1 and 3. You can change anything on your PC, but Sync can't send it.

### Sync

The top bar shows whether there's anything to sync. Open it to see what has changed. Choose a change to compare it with the version before, and undo it if you don't want it. Then choose **Sync**. That saves a snapshot, brings in what's new on GitHub and sends your changes to your fork. Chats stay on your PC.

### Try things without changing anything

```powershell
dotnet run --project app --launch-profile example
```

This opens a throwaway copy of the example at http://localhost:5211. Each start is a fresh copy.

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

Three of them use the example campaign, and are skipped when it isn't in `library`.

## Safety

- The app has no sign-in. It answers only to this PC, so don't open its port to your network or the internet: a campaign holds GM secrets.
- The chat runs the Claude Code on your PC with your own sign-in, and uses your own plan or API credit. It is given no tools, so it can't run commands or read and change files.
- Only run a copy of this app from someone you trust. A changed copy can do anything your account on this PC can.
- Found a security problem? Use **Security > Report a vulnerability** on GitHub instead of an issue, so it can be fixed before others see it.

## If something doesn't work

| What you see | What to do |
|:--|:--|
| Claude Code was not found | Do step 3. If `claude` works in PowerShell, restart the app from a new PowerShell window. |
| GitHub didn't accept this PC's sign-in | Run `git push` in the campaign's folder once. |
| Git asks who you are | Do step 2. |
| The address is already in use | GM Studio is already running in another window. |
| The list of campaigns is empty | Check that the campaign is in `library`, with its `campaign.md` directly inside its own folder. |

## License

Copyright (C) 2026 Cullen Sarles. GM Studio is free software under the [GNU Affero General Public License, version 3](LICENSE). You can use, change and share it. If you share a changed version, or let others use one over a network, you have to offer them its source under the same license. It comes with no warranty. Your campaigns are yours, and the license doesn't cover them.
