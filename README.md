# Fawntastiq

**Remote desktop for Windows that asks first.** See a friend's screen, help your parents with their PC or reach your own, with one small app and a five-digit ID. No account, no sign-up and nothing you have to install.

A little fawn keeps you company while it connects, naps when sharing is paused and perks up when a file arrives.

## Download for Windows x64

| Download | Pick it if |
|---|---|
| [**Installer**](https://github.com/MeAnantKaal/Fawntastiq/releases/latest/download/Fawntastiq-Setup.msi) | You want Fawntastiq in your Start menu. Installs for your account, no administrator needed. |
| [**Portable**](https://github.com/MeAnantKaal/Fawntastiq/releases/latest/download/Fawntastiq-Portable.exe) | You want one file to run from anywhere, with nothing installed. |
| [**Source code**](https://github.com/MeAnantKaal/Fawntastiq/archive/refs/tags/v1.0.2.zip) | You want to [build it yourself](#build-it-yourself). |

## Connect in three steps

1. Open Fawntastiq on both PCs.
2. Type the other PC's five-digit ID, choose **View only** or **Remote control** and select **Connect**.
3. The person on the other side checks who is asking and approves or declines. A PC that trusts yours lets you straight in.

Windows may warn you about the download because the app has no paid publisher certificate. Get it only from this page.

## You stay in charge

- Nothing is shared until you approve it, unless you chose to trust that PC. View only is the default.
- Trust is one-way. A trusted PC can view and control yours without asking, even while you are away, so trust only PCs you control.
- Your own mouse and keyboard always come first.
- Take control back, pause or stop at any time. **Ctrl + Alt + F10** ends sharing at once.
- Every file needs your yes. Clipboard sharing needs both people to turn it on, and sound needs a yes from the person sharing unless the other PC is trusted.
- Block any ID. If a PC you know turns up with a different key, the connection stops.

## What you can do

- **Watch or take over.** Switch between viewing and controlling during a session.
- **Stay sharp and smooth.** Up to 2560 × 1440 and up to 120 frames a second, using your graphics card where it can. What you get depends on both PCs and the network.
- **Send files and folders** from the chat or the toolbar, or drop them onto the screen.
- **Chat** beside the session.
- **Point things out** with a laser, pen, arrow or circle.
- **Share the clipboard, pictures and stereo PC sound**, each switched on separately.
- **Reach your own PCs** when you are away: start in the tray at sign-in, and wake a sleeping PC on the same network if Wake-on-LAN is turned on for it.
- **Choose a screen**, zoom in, go full screen or save a screenshot.
- **Keep your PCs close** with favorites, groups, nicknames and session history.
- **Make it yours** in light or dark, with a toolbar that shows only the tools you want.

## How your PCs find each other

Connection requests travel through the public ntfy.sh service. After you approve, the session is encrypted and goes through a temporary Cloudflare tunnel, or directly between the two PCs if the tunnel cannot be set up. On a trusted home or office network, turn on **Local network only** in Settings on both PCs to skip those services.

A five-digit ID is a short address, not a password. Approve only people you know and trust.

## Good to know

- Windows x64 only. Use the same version on both PCs.
- A locked screen or an administrator prompt cannot be shown to the other side.
- Coming from 1.0 or an early 1.0.1 download? Download the app once again and replace your old copy.
- Trust set before 1.0.2 has to be set again.
- The app checks this page for signed updates. You can turn that off in Settings.

## Build it yourself

You need Windows x64 and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Download or clone this repository, open a terminal in its folder and run:

```powershell
dotnet publish Fawntastiq.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o release
```

The app is `release\Fawntastiq.exe`. To make the installer from it, install [WiX](https://wixtoolset.org) once and build the package:

```powershell
dotnet tool install --global wix --version 4.0.6
```

```powershell
wix build Installer.wxs -arch x64 -d AppVersion=1.0.2 -o release\Fawntastiq-Setup.msi
```

The video bridge and network libraries are included already built, in `Vendor` and `portable`. To rebuild the video bridge you also need Visual Studio 2022 Build Tools and the Windows SDK; see `Native\build.cmd`.

If you change the app and share it, edit `ReleaseSettings.json` to point at your own releases, or turn off update checks. Otherwise a newer official release can replace your build.

[How it works](TECHNICAL.md) has more detail. Third-party notices are in `Vendor`.
