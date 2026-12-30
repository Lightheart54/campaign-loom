# Offline test

Checks what phones can do at a table with no internet. The page is `site/trial/`, at campaignloom.net/trial once it is on `main`. `table.cs` is the laptop's side.

## First, on every phone

Turn off any VPN, also one that is part of the phone plan. In the first real try, Google Fi's VPN kept an Android phone from reaching a laptop on the same Wi-Fi, with "connection aborted". Ad blocker and security apps can do the same.

Android 17 and later can also keep a browser away from nearby devices until the phone's owner allows it. In the phone's Settings, open Apps, Chrome, Permissions, Nearby devices, and choose Allow. Chrome can also ask for this page itself: choose Allow there too.
The page can see only the second one, so it shows how to do the first on every phone with Android 17 or later.

## On your own

You need the GM's Android phone and a computer.

1. Do part 1 on the phone: add the page to the home screen, then open it with mobile data and Wi-Fi off.
2. Open the page on the computer and show the key in part 2. Scan it with the phone.
3. Turn on the phone's hotspot, with mobile data off if the phone allows that, and join it with the laptop. Run `dotnet run trial/table.cs` from the repository, open http://localhost:5299 and scan the code.
4. If the laptop has a camera, link it to the phone in part 3. Its page must have been opened with internet before. This tries the link without the group, though not between two phones.

## With the players, about ten minutes

Before they come, every player opens the page once with internet and does part 1.

1. The GM's phone is the hotspot, with mobile data off. Every player joins it.
2. In part 3, the GM links each player in turn. Include at least one iPhone and one Android phone.
3. The GM sends a test message, and each player sends one back.
4. Leave it for five minutes. One iPhone and one Android phone are locked for a minute, then unlocked, and then switch to another app and back.
5. Everyone copies the results at the end of the page and sends them to the GM.

Not covered: a GM on an iPhone or a tablet.

The page uses [jsQR](https://github.com/cozmo/jsQR) (Apache 2.0) and [qrcode-generator](https://github.com/kazuhikoarase/qrcode-generator) (MIT).
