## Install it on Windows

1. Download **CampaignLoom-win-x64-Setup.exe** below. You don't need the other files.
2. The installer isn't signed yet, so Windows may block it. If you trust this page, right-click the file in your Downloads folder and choose **Properties**. At the bottom of the **General** tab, tick **Unblock**, then choose **OK**. If there is no **Unblock**, go on.
3. Open it. If Windows still says it protected your PC, choose **More info**, then **Run anyway**.
4. Campaign Loom opens in your browser. After that, start it from its icon on the desktop or in the Start menu.

It is made for 64-bit Windows 10 and 11, and needs no admin rights.

**If Smart App Control blocks it:** some Windows 11 PCs have this turned on, and it has no **Run anyway**. We suggest leaving it on and [trying Campaign Loom online](https://campaignloom.net/app/) until the installer is signed. [What else you can do](https://campaignloom.net/download.html#smart-app-control)

## Install it on a Mac

<!-- with-apple-chip -->1. Choose **About This Mac** in the Apple menu. If it says **Chip**, download [CampaignLoom-osx-arm64-Setup.pkg](https://github.com/Lightheart54/campaign-loom/releases/download/vVERSION-apple-chip/CampaignLoom-osx-arm64-Setup.pkg). If it says **Processor**, download **CampaignLoom-osx-x64-Setup.pkg** below.
<!-- without-apple-chip -->1. Choose **About This Mac** in the Apple menu. If it says **Processor**, download **CampaignLoom-osx-x64-Setup.pkg** below. If it says **Chip**, the installer for your Mac isn't ready yet. It will be added here, so please look again later.
2. Open it. The installer isn't signed yet, so macOS blocks it. Choose **Done**, not **Move to Trash**.
3. If you trust this page, open **System Settings > Privacy & Security**, scroll down to **Security** and choose **Open Anyway**. The button is there for about an hour. Confirm with your password.
4. Go through the installer. Campaign Loom opens in your browser. After that, start it from **Applications**. It has no icon in the Dock.

It is made for macOS 14 and later.

## Update from an older version

- **If the first page has an Updates link**, choose that. Campaign Loom then downloads and installs the new version itself.
- **If it doesn't**, quit Campaign Loom on its first page, then install this version over the old one. If the setup fails, wait a minute and run it again.
- Your campaigns and settings stay.
- **Coming from 0.1.0?** Your campaigns are updated the first time you open the app. It saves a backup of their text files first. After that, 0.1.0 can't open them, so update every computer you use for the same campaign.

## Good to know

- **To stop it**, choose **Quit Campaign Loom** on the first page. Closing the tab leaves it running.
- **To look around first**, choose **Try the example** on the first page.
- **AI is optional.** Claude needs a paid Claude plan or API credit.
- **Your campaigns** are in the **Campaign Loom** folder in your user folder, unless you chose another one. Removing the app leaves them there.
- **To keep a backup**, open the campaign's Sync page from the top bar and choose **Save a copy**, or connect GitHub.
- **New versions** are announced on the app's first page. You decide when to install them.

## Licenses and source

Campaign Loom is free software under the [GNU AGPL, version 3](https://github.com/Lightheart54/campaign-loom/blob/vVERSION/LICENSE), with no warranty. Its source is the code at tag `vVERSION`, also attached below.

The installers also contain Git (GPL, version 2, with its license in the app's `git` folder): [Git for Windows](https://github.com/git-for-windows/git) 2.56.1.2 on Windows, and [dugite-native](https://github.com/desktop/dugite-native) 2.56.1-1 on Macs. They contain [.NET](https://github.com/dotnet/dotnet) (MIT), [MudBlazor](https://github.com/MudBlazor/MudBlazor) (MIT), [Velopack](https://github.com/velopack/velopack) (MIT), [YamlDotNet](https://github.com/aaubry/YamlDotNet) (MIT), [Markdig](https://github.com/xoofx/markdig) (BSD, 2-clause) and [OpenTelemetry](https://github.com/open-telemetry/opentelemetry-dotnet) (Apache, version 2).
