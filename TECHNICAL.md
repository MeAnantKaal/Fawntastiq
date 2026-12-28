# Fawntastiq

**Remote desktop for Windows that asks first.** One small app and a five-digit ID let you see another PC or take control of it, once the person there says yes. No account, no sign-up and nothing you have to install.

- **You decide.** Every new connection needs your approval unless you chose to trust that PC. View only is the default.
- **Sharp and smooth.** Up to 2560 x 1440 at up to 120 FPS, with hardware encoding where the graphics driver supports it.
- **More than a picture.** Files and folders, chat, annotations, clipboard, PC sound and multiple displays.
- **Friendly.** Light and dark themes, a toolbar you can trim and an animated fawn that reacts to what is happening.

See [the quick guide](portable/Read-me.txt) for the two-PC workflow. The text for the public download page is in [GitHub-Readme.md](GitHub-Readme.md).

## Session controls in 1.0.2

Physical input on the host releases held remote keys and buttons and takes priority until two seconds of inactivity. The host can revoke control or stop sharing at any time.

Trust is one-way. After an approved connection, use the shield beside a saved PC to let it view and control this PC without a prompt while the app is running. When that PC next connects, it is told and invited to trust back. With trust both ways, neither side has to approve. Trust saved by earlier builds only worked when both sides had given it, so it must be set again. Each new session still verifies the saved keys and a fresh signed challenge. File offers start disabled for automatic approvals. Revoke trust in either device editor or block or remove the device. Stop an active session separately.

The viewer toolbar settings (sliders icon) control automatic hiding and individual tools. Move to the top edge to reveal the bar. Double-click in view-only mode or press F11 for full screen. Ctrl + Shift + 1 through 5 select pointer, laser, pen, arrow and ellipse. Ctrl + Shift + 0 clears annotations.

## Build

Distribute **Fawntastiq-Portable.exe** for portable use or **Fawntastiq-Setup.msi** for a per-user installation. Close the app before switching formats. Both use the same profile. If sign-in launch was enabled, disable it in the old copy and enable it in the new copy.

Run `./Package-Installer.ps1` to package the existing signed release without rebuilding the app. The script checks the manifest signature and portable hash and obtains WiX from NuGet on first use. The MSI itself is not Authenticode signed. The release script packages both formats automatically.

 Use the .NET 10 SDK on Windows. The pinned cloudflared binary and its license are in portable. Tunnel.cs checks the binary hash before starting the process. To update it, verify the upstream digest and update the pin and notice together.

```powershell
dotnet publish Fawntastiq.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o release

```


## Tests

- Run `dotnet run --project Tests/Smoke` to exercise permission boundaries, decline, ID requests, display and disconnect with a simulated desktop and local transport.
- Add `-- --lan` to test direct connections and permission transitions using generated data. Add `-- --internet` to run the view-only workflow through ntfy.sh and Cloudflare using temporary identities and a generated image. Use `-- --internet --fallback` to simulate failed tunnel setup and require WebRTC instead.
- Run `dotnet run --project Tests/Signals -- --identity` to open the Windows user key twice, compare IDs and check a signed request locally.
- Run `dotnet run --project Tests -- --long` for a five-minute synthetic transport test.

## Local P2P

Enable **Local network only** in Settings on both PCs and save. Disable it to return to Internet mode. Local mode uses IPv4 multicast group 239.255.73.53 on UDP port 47353. The approved host binds a temporary TCP port on the receiving interface. The viewer checks the offered IP against the source of the signed reply. No third-party request service or cloud tunnel runs in local mode. Copy the published executable as Fawntastiq-Local.exe for local-only distribution.

## How it works

Each user profile has a Windows CNG ECDSA key. The five-digit locator is derived from the public key and is not a password. No central registry guarantees uniqueness. The app checks signed, timestamped requests, limits repeated prompts and remembers successful peers' public keys in LocalAppData. Verify who is requesting access separately, especially on first contact.

The Internet mailbox subscribes to a public ntfy.sh topic while the app is open. Signed messages include public identity and request information. They request no caching. After approval the host first opens a temporary Cloudflare Quick Tunnel with certificate-pinned TLS and a one-use secret. If that connection fails, the host tries WebRTC. Its session descriptions are compressed and encrypted with AES-GCM using an ephemeral key wrapped for the viewer with RSA-OAEP. A Google STUN endpoint helps ICE discover public addresses. The direct path carries frames and input over an ordered, reliable DTLS/SCTP channel. Active sessions have no duration limit. Update both endpoints to the current protocol. See recovery below.

The standalone build embeds libdatachannel and cloudflared. Components.cs checks their SHA-256 hashes and stages them under the local user profile when needed. WebRTC requires the native Visual C++ runtime. If loading fails, Fawntastiq attempts the tunnel path. Run `Fawntastiq.exe --licenses` for bundled notices.

The optional private TCP relay in Relay replaces Cloudflare for the data stream. Set DESKPAIR_RELAY to the same host and port at both ends. The relay has no account system. Restrict access to trusted clients. Request delivery still uses ntfy.sh.

## Internet recovery

The host keeps the approved key, session token, viewer and access decision while switching paths. In internet mode a temporary Cloudflare connection opens in the background as soon as direct WebRTC starts. The tunnel exchanges short health checks every two seconds and carries no desktop or input while idle. Both sides must consume the takeover marker before sending media. An unavailable backup is retried with increasing delays while the direct session continues. The replacement standby is prepared again after a return to WebRTC.

Closed WebRTC channels trigger recovery immediately. A ready standby shortens the silent stall watchdog from twelve seconds to two. While the image stays unchanged, small progress messages prevent an idle screen from being treated as a stall. During a switch input is paused and queued input is discarded. If the backup is unavailable, creating a new tunnel can take tens of seconds. Standby setup requires ntfy and internet connectivity. A continuous two-minute failure to establish a route ends the session.

A working Cloudflare connection stays active. If it drops, the host tries a fresh tunnel before falling back to WebRTC. Stopping the session cancels pending recovery.

Run `dotnet run --project Tests/Smoke -- --internet --cycle` to simulate a failed initial tunnel, break the WebRTC fallback, confirm Cloudflare takes over and check that revoked control stays off. Use `--internet --stall` for silent data loss and viewer cancellation during recovery.

Use the additional flag `--silent-cycle` with `--internet --cycle` to simulate a silent stall on one peer after both standby checks pass.

## Session quality and measurements

Auto starts at native resolution within the streaming cap and targets 60 FPS in Standard mode. After five quiet seconds the host checks for changes once per second and skips duplicate frames. Input or sustained motion restores active capture. Open the quality menu for Frame rate and Optimize for. Each PC remembers its choices. The viewer can pin any of five width presets or select Original to preserve the selected display size up to 2560 x 1440 (1440 x 2560 in portrait). Larger screens scale proportionally. The separate FPS limit can be Auto, 15, 30, 45, 60 or 120. These are ceilings. Actual performance depends on motion, both CPUs and the network. No control permission is needed.

Update both PCs together for protocol v12. At 921,600 pixels (720p) or above, the sender tries NVIDIA NVENC, Intel Quick Sync via the Windows Media SDK runtime, then an AMD hardware H.264 Media Foundation transform. Driver support varies. A missing or failing hardware encoder falls back to Windows software H.264. The receiver tries Direct3D 11 video decoding on larger frames. A GPU decoder failure requests a new keyframe for software decoding. JPEG is the final fallback. Set DESKPAIR_SOFTWARE=1 before launch to disable GPU capture and codecs. DESKPAIR_ENCODER=intel or amd selects a specific encoder with CPU fallback.

Primary display capture uses DXGI Desktop Duplication with GDI startup and fallback. Downscaling and display still use CPU memory. In control mode, moving into the viewer uses the local Windows pointer with common cursor shapes supplied by the host. Leaving the viewer or returning to view only restores the pointer in the stream. Custom cursors map to an arrow.

Standard is the default content mode. Text increases quality and limits Auto FPS to 20. Motion reduces per-frame quality and raises Auto FPS up to 60. Manual FPS overrides either mode. The adaptive resolution control remains independent.

Intel headers are from Intel Media SDK intel-mediasdk-23.2.2. The NVENC interface header comes from FFmpeg nv-codec-headers n12.1.14.0. See Vendor/NOTICE.txt.

The sender tracks the lowest send-to-decode delay per connection. Three consecutive samples at least 70 ms above that baseline reduce the H.264 target bitrate by 30%, down to 20% of the preset target. Twenty samples within 25 ms allow a ten percentage point increase. Cooldowns limit changes. This also works with a fixed resolution. Hover over the metrics for the codec, recent video Mbps and cumulative received video MB. These exclude transport overhead and input. Run `dotnet run --project Tests/Smoke -c Release -- --video` to check generated video, bitrate changes and software override.

 The executable includes the x64 bridge in Vendor/DeskPairVideo.dll. To rebuild it from the project root with VS 2022 Build Tools and the Windows SDK, run `Native\build.cmd` and update the SHA-256 pin in Video.cs after verifying the build.

 The sender validates the profile index and uses it until the viewer switches back to Auto or ends the session. Permission changes and transport switches preserve this choice. Run `dotnet run --project Tests/Smoke -- --toolbar` to test the quality menu, decoded dimensions, telemetry, small windows and full screen with synthetic images.

Connection details shows the active route independently of standby state. Resolution comes from decoded frames. FPS counts decoded frames over a rolling two-second window. A desktop with little activity sends few frames. Ping is an application-level round trip over the active encrypted stream, measured with a monotonic timer. Stale measurements reset when the route changes or an echo times out.

## Automatic quality

The host measures send-to-decode acknowledgement time on each route. At least three consecutive samples of 260 ms or a severe 650 ms delay steps down the quality. A cooldown prevents cascaded reductions from a single burst. A return to higher quality needs 12 consecutive samples of at most 145 ms and 3.5 seconds since the last change. Below Native, five fallback profiles range from 1600 pixels wide down to 640. Auto FPS ranges from 60 down to 10 as the profile changes. Profile width is capped by the original screen width. Use `dotnet run --project Tests/Smoke -- --quality` to delay acknowledgements and check decoded image sizes.

## Interface

The home screen uses Cream or Cocoa, with an animated fawn beside your five-digit ID. The fawn also appears while connecting, on the approval and sharing screens, over a paused or locked remote screen and in the update window. Click it for a reaction, or clear Show the fawn in Settings to hide it. Its films in Vendor/Fawn are generated from design/fawn-states.html with design/fawn-export.py and design/fawn-pack.cs. Copy your ID with the copy icon or paste a remote ID with Paste. The shield opens Privacy. The host sees the calling ID, caller key and requested permission. Negative frame sizes convey permission changes inside the encrypted stream. Downgrading releases held input on the host. The main host window shows the active permissions. View-only is the initial selection.






## Session tools

Install the same build on both PCs. The chevron hides the viewer toolbar and leaves a small arrow at the top center to reopen it. Chat opens separately. The folder opens transfers, the clipboard, picture and speaker buttons switch text, image and sound sharing, and the host shield opens keyboard, mouse, display and drawing permissions. The monitor menu selects a display and the camera button saves a screenshot. The power button leaves the session. The sun or moon button switches between light and dark. Zoom, annotations and keyboard shortcuts have separate toolbar icons. F11 toggles full screen. Move the pointer to the top edge to reveal the bar.

- Clipboard sharing requires both people to opt in. For PC sound, the viewer asks with the speaker button and the host answers once per session (a trusted PC is not asked). Incoming chat opens the chat window without taking the keyboard. Newly copied plain text up to 64 KiB and images have separate sharing controls. Windows WASAPI captures the default output mix, including notifications, and sends 48 kHz stereo AAC at 128 kbit/s through the codec built into Windows (16 kHz mono PCM to older builds) over the approved session. The microphone is never selected. Chat stays in the window for the session.
- Choose a file or drop a file or folder on the viewer or the Files panel. The recipient chooses Accept or Decline. Each 48 KiB chunk is acknowledged. Cancellation deletes the partial file. Fawntastiq does not launch received files.
- The primary display is the default. The host can allow display switching and revoke it. Secondary displays use GDI capture. The arrow, ellipse, pen and laser appear on a click-through host overlay. The host can clear or disable marks. Escape or right-click returns the viewer to normal pointer mode.
- Zoom ranges from 25 to 400 percent. Middle-drag pans at fixed zoom. Original size means one image pixel per viewer pixel. Select Original in the quality menu for the full source resolution up to the streaming cap.
- During control, a keyboard hook sends Alt + Tab, the Windows key, Alt + Esc and Ctrl + Esc to the remote PC while the pointer is over its screen. Keep shortcuts on this PC leaves those and Ctrl, Alt and function shortcuts on the viewer. Ctrl + Alt + Del and Windows + L stay local.
- A locked host or an admin prompt cannot be captured. The viewer shows a notice and the picture returns afterwards.
- The app checks for updates at startup and every four hours. In the tray it shows a notification.
- A route change preserves chat, quality and base access. What both people were sharing (clipboard, images and sound) resumes by itself. For privacy, extra display access resets, and pausing clears all sharing. Accepted transfers resume from the saved offset during automatic recovery.
- Test with `dotnet run --project Tests/Smoke -c Release -- --tools`. The test uses generated files, an in-memory clipboard per peer, synthetic audio and simulated monitors.

## Devices and history

The home screen lists favorites, followed by the five most recently connected unpinned PCs and older devices. Choose View only or Remote control before clicking a device. Requests require approval unless the PC being connected to trusts the caller. A star pins a PC. Use the three dots or right-click to set a local nickname, check availability or remove the entry. Removing it clears its history and keeps the existing identity pin for ID conflict checks.

The app exchanges the Windows computer name inside an approved stream. Names, private nicknames, favorites, last connection times and the last 100 completed sessions are stored in `%LOCALAPPDATA%\DeskPair\connections.json`. History shows who shared their screen, the local start time and the duration including recovery. Each PC records confirmed access and mode switches. Older entries show the requested mode only. Select a session for connection routes and details. Declines and failed attempts are omitted. Previously verified peer files supply IDs and approximate last connection dates on first use. Previously unrecorded sessions are not recreated.

The refresh icon beside Groups checks up to five saved PCs (favorites first) on the selected network. Individual checks are available through the device editor. LAN availability can be checked automatically at startup. Internet checks are manual, using signed requests over the existing public signaling service. They disclose signaling metadata to that service. Responses are limited to previously saved identities, expire after 90 seconds and never grant screen access. Paused, unreachable and older peers may show No reply.

Automatic recovery is scoped to an approved session. Local and private-relay streams use fresh connection material, retain the viewer and current permissions, release held keys and retry for up to two minutes. An explicit disconnect ends the session. Internet mode retains its existing WebRTC and Cloudflare recovery.

Run `dotnet run --project Tests/Smoke -c Release -- --devices` for generated device records, ID paste, status, history, nicknames, favorites, legacy import, fresh approvals and simulated private-relay loss.

## Security and privacy

Fawntastiq remembers the key for each connected ID. Confirm who is
calling on first contact. A matching key does not grant access. A changed
key stops the connection. Block an ID on the request screen or manage
blocked IDs under Privacy on the home screen.

When sharing, use the shield for keyboard and mouse permissions and the folder for transfers.
Each file still needs acceptance. Clipboard text and audio require both
people to opt in. Pause sharing blanks the viewer, stops new capture and
cancels transfers. Anything already seen or saved stays with the viewer.
Resume starts in view only. Turn clipboard, image or sound sharing on again if needed.

Both screens show elapsed time. To end sharing immediately, use the
shortcut shown under Stop sharing (Ctrl + Alt + F10, or F9 with the same
modifiers if F10 is busy). If both are busy, click Stop sharing.

## Settings and everyday use

Open the gear beside Devices for Settings. Select the moon or sun after Pause on the home screen to switch themes instantly. The choice saves automatically. Minimize the home window to put Fawntastiq in
the Windows system tray. Click the icon to restore, or right-click for
Copy ID and Exit. Starting the app again while it is running brings up its window. Open Fawntastiq when I sign in starts it in the tray, and trusting a PC offers to turn that on. PCs that have connected before are sent a Wake-on-LAN packet when you connect again from the same network; the sleeping PC needs wake on network enabled in its firmware and adapter settings, and a lock screen after waking cannot be captured. Closing the home window also keeps the app running in the tray; clear Keep running in the tray when closed in Settings to exit instead. The copy
button beside Your ID also works directly from the home screen.

Incoming requests restore the approval window and play the Windows
notification sound if enabled. The Windows sound scheme and volume
apply. Starting Fawntastiq at sign-in is optional and off by default.
Keep the EXE in a stable location. Disable startup before moving it,
then enable it again from the new location. Launching at sign-in
does not grant access.

Fawntastiq remembers the home position, device list visibility, and the
viewer window size and position on this PC. It fits restored windows
to the available desktop. Each saved remote PC remembers its own
quality preset, FPS limit and Standard, Text or Motion choice. New PCs
start on Auto. Removing a saved PC removes its quality preferences.

During an approved session, Fawntastiq asks Windows to prevent automatic
system sleep by default. Display timeout and manual sleep still work.
Turn this off in Settings if you prefer. Settings stay in
%LOCALAPPDATA%\DeskPair alongside the local connection list.

## Connection health and picture quality

Home shows Offline when Windows reports no connection and Retrying
when Fawntastiq cannot reach the request service. Hover over the label
for details. After a session you initiated, Reconnect requests the
same mode from that ID. The normal trust and approval rules apply.

Hover over the dot beside the access mode for connection health.
The pulse icon shows the route, resolution, frame rate, latency and data usage.
Open the sliders for stream quality. The pointer requests control and the eye
returns to view only. The side in use reads Viewing or Controlling. Collapse the toolbar with the chevron.
It uses round-trip time and how much that time varies. The theme accent means good,
amber is fair, red is poor, and gray means a measurement is pending.
Changing adapters refreshes signaling and checks the active connection.
If a route fails, recovery still depends on a working network and a
reachable peer. The two-minute outage limit still applies.

Cloudflare stays first. Recent routes can adjust the time allowed for a WebRTC fallback. No network addresses are stored for this preference.

Fawntastiq sharpens downscaled frames on supported presets and can send
one higher-quality still after about a second without visual changes.
Large stills and congested links skip this extra update. Auto can
temporarily reduce color precision on slow links. Frame scheduling
limits catch-up bursts. Wheel events are spread over short intervals
for smoother scrolling in applications that support partial steps.

## Productivity and devices

Use the same release on both PCs (protocol v12). Press F1 for shortcuts
or use the keyboard icon. The camera button saves
the current remote frame as a PNG on the viewer PC.

Drop one file or folder on the viewer or in the Files panel. Ctrl + V in
Files also accepts one copied file or folder. Accept saves to Downloads / Fawntastiq with a numbered suffix for duplicate names.
Fawntastiq stages folders temporarily on disk. Allow extra space for a
copy on the sender and two copies on the receiver. Supported folders
have at most 10,000 entries and 60 nested levels. Links, junctions,
reserved names and existing destination folders are refused.

An accepted transfer resumes during automatic recovery in the same
approved session, provided both ends still have the transfer open.
Cancel, privacy pause, disabling transfers or ending the session
discards partial data. Send a new offer after a manual reconnect.

Each person turns on the Text clipboard and Images buttons separately.
Only newly copied items are shared after mutual consent.
Text over 65,536 UTF-8 bytes shows a warning. Images are limited to
8 MB as PNG, 12 megapixels and 8192 pixels per side.

Search Devices by PC name, nickname, group or ID. Click a device once
to request a session. Use the three dots to set its group and write
private notes. Hover over the row for its last confirmed appearance.
A status check refreshes last seen when a signed reply arrives.

Open Groups beside search to filter the list or import and export
favorites. A favorites JSON file includes IDs, public keys, PC names,
nicknames and groups. Notes, history, blocks and permissions stay local.
Use only trusted files. Import skips blocked or conflicting IDs and
preserves local entries. Verify each new contact before approval.

## Session privacy and reports

Open Privacy > Session privacy to opt into any of these local settings.

- Clear the last received clipboard item on disconnect if you haven't
  copied anything else. Windows clipboard history is unaffected.
- Keep up to 100 completed file and folder names per session. Switching
  this off removes the saved names. Favorites exports omit them.
- Show a reminder in the main window every 15 minutes.
- Keep a local diagnostic log of timestamps and fixed event codes.
  View log shows the latest 16 events. The log resets at about 64 KB.
  Switching logging off removes the file. Fawntastiq never uploads it.

The main host window shows session data and available permissions. Hover over
the viewer timer for permissions and total data. Select a History row
for duration, routes, average FPS, upload and download totals. These
are application bytes for active streams, excluding transport overhead,
signaling and standby traffic. The host counts acknowledged frames and
the viewer counts displayed frames. Paused time counts toward duration.

Only one regular copy runs per Windows session. Use the tray icon if
already running. A signed request with an incompatible supported version
shows an update notice. Older clients may still time out silently.
Use matching builds. On startup Fawntastiq removes abandoned app settings,
connection list and runtime extraction temporary files over an hour old.
Check your chosen download directory for partial files after a crash.

## UI development and practice sessions

All app windows use FawnWindow except the transparent annotation overlay. For dialogs laid out at 96 DPI, add controls first and call PrepareDialog once before showing. Use KeyButton, FawnCheck, FawnText with Theme.Field, FawnList, FawnProgress, FawnPrompt, Theme.Tips and FawnMenu. Apply FawnMenu.Configure to nested dropdowns. Keep the system file and folder pickers for Windows shell integration.

Run the Smoke project with --windows, --drawer and --themes separately for local UI snapshots. Use --devices --privacy --toolbar --tools together for the simulated session suite.

Run dotnet run --project Tests/Playground for interactive practice, or add -- --verify for the two-direction practice check from the repository root. See [the practice guide](Tests/Playground/Guide.md).
