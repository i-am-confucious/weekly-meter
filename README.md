# Weekly Meter

An always-on-top Windows widget for weekly and five-hour Codex limits, estimated time remaining, local chat activity, and Skydive microphone status.

<img src="widget.png" width="216" height="58" alt="Example showing 64% left and an estimated 32 hours remaining">

**[Download WeeklyMeter.exe for Windows x64](https://github.com/i-am-confucious/weekly-meter/releases/latest/download/WeeklyMeter.exe)** · [Release notes and checksum](https://github.com/i-am-confucious/weekly-meter/releases/latest)

1. Open the ChatGPT desktop app with Codex and sign in on this PC with your own account. Codex must report a five-hour or weekly window for the percentage to appear.
2. Save **WeeklyMeter.exe** in a writable folder you plan to keep and run it. The Windows x64 build includes .NET. There is no Windows Authenticode certificate, so Windows may display an unknown publisher warning.
3. Drag the widget to move it. Click it for usage details and activity. Click outside the panel or use × to collapse it. Running the executable again opens the panel.

**Start with Windows** is optional and initially off. If enabled, the widget registers the current executable under the current user's Windows Run key. Disable it before moving or deleting the file. **Exit** stops the widget and its private Codex client. The widget saves the position after a drag in `%LOCALAPPDATA%\WeeklyMeter\position.txt` and your window and update choices in `settings.json` there.

## Choose an allowance

Click **Weekly** or **5 hours** at the top of the panel. Each has its own remaining percentage, estimate, reset time and alert history. A **5h** badge marks the short window. While the microphone indicator is lit, **5h** moves beside the percentage.

The widget uses the actual windows reported by Codex. If only one is available, it selects that one and dims the other. When both are available, it starts with weekly and remembers your choice. Hover over either option to see the last reading. Switching changes what the widget displays. It does not change the limits on your account.

## Updates

**Coming from v1.2.1 or earlier?** Click **Exit** on the old overlay, replace the executable with the [latest download](https://github.com/i-am-confucious/weekly-meter/releases/latest/download/WeeklyMeter.exe) and run it once.

**Auto-update** is on by default in v1.3.0 and later. The standalone app checks GitHub at startup and every six hours. It retries a failed check after an hour. Choose **Check** in the panel to check for and install a signed update immediately. Your position, startup setting and selected window survive the restart.

- **Yellow bulb** in the upper left means a newer stable release has a verified publisher signature. Click it to open the update controls. With **Auto-update** on, the meter downloads the app and waits at least 30 seconds and until the panel is closed before restarting. Select **Install** to skip the wait. With **Auto-update** off, v1.4.0 and later still check for notices and signatures but only download the app when you request installation.
- **Yellow !** after an upgrade opens **What’s new**. The notes are built into the app and work offline. Click outside to read them later or choose **Got it** to dismiss them for this version. The meter saves the last version you acknowledged in its local settings. A newer available update takes priority in the same corner.

Checks use the public GitHub releases API. No account details, usage data or chats are sent with those requests. The updater verifies a separate publisher signature covering the version and executable SHA-256, checks the downloaded bytes and retains the previous executable until the replacement starts. The app handles the `.sig` file automatically. A source push alone does not trigger an update.

## Balloons and settings

A new task bubbles into the red count. When the count drops, a balloon splits away and floats up. If the meter is on your primary screen and a monitor shares the upper edge above the meter with enough room for the row, balloons keep rising to the top of that monitor. Otherwise they stay on the meter’s screen. Sweep the pointer across the balloons to pop them. Clicks pass through to other apps. The balloons reflect changes in local activity, including tasks that go quiet. Large changes use up to five bubbles at once. Once the row fills, balloons stack in the same space.

Hold **Ctrl** to aim without popping. Hold the **left mouse button** too and move near the balloons to push them around. Release to let them settle. Start the drag on the meter to avoid clicking the app behind the balloons. The balloons nudge each other as they land or drift back.

Click the meter and open the gear to change these settings.

- **Task balloons** keeps departing balloons at the top. Turn it off to have them pop as they leave. **Clear balloons** removes the current row.
- **Balloon pop sound** plays a short pop when you sweep across a balloon. **Balloon rustle** varies the sound of balloons brushing each other. Clearing balloons is silent.
- **Merge sound** plays a quiet bloop when a bubble joins the count. **Split sound** plays a stretch as it leaves. Both work with **Task balloons** off.
- **Animations** controls the moving count, balloons and reset animation. Turning it off or using Windows reduced motion also mutes the bubble sounds and preserves your choices.
- **Volume** adjusts all Weekly Meter sounds. Set it to 0% to mute the meter. The default of 70% keeps the previous sound levels.
- **Reset sound** controls the reset chime independently. Turning off both animations and reset sound silences reset alerts and hides the celebration.

The meter keeps balloons in memory until popped, cleared, disabled, or the account changes or app exits. While balloons are present, it compares successive pointer positions locally and checks whether Ctrl and the left button are held. It saves no input history.

## Reset alerts

After the first reading establishes a baseline, a renewal of the selected window triggers a three-second confetti animation and a short chime. A substantial early refill to full can also trigger it. The widget waits for Codex to report the change. Use the bell beside Refresh to preview the effect without spending a reset or clearing a pending alert.

If Windows is locked, disconnected, showing a screen saver or secure prompt, or idle for at least 60 seconds, the alert waits for your return. The widget checks the last input time and desktop status only when an alert is pending. It records no keystrokes. Missed resets combine into one alert. Reduced motion in Windows keeps the confirmation and removes the moving confetti. Sound follows your existing Windows volume and mute settings.

To avoid repeats after restarting, the widget keeps a small marker per account and window under `%LOCALAPPDATA%\WeeklyMeter`. Its filename uses a digest of the account identifier. It stores a reset timestamp and flags for refill detection and pending delivery. It contains no sign-in credentials, raw account ID or chat content.

## Reading the display

- **Percentage left** comes from the selected window. The widget uses [Codex App Server](https://developers.openai.com/codex/app-server/) with a private standard input/output connection. It reads both windows on launch, about every 30 seconds while connected, on relevant change notifications, and when you refresh. A failed refresh marks the last reading as stale. A past reset invalidates it.
- **Smart** is the default estimate for how long your remaining allowance will last. The brain icon marks a Smart estimate. Hover over the time to see **Continuous** with a clock in the same space. Move away to switch back. The clock also appears when Smart has too little data to adjust the estimate. Hover to see why.
- **Continuous** assumes the current pace continues. Before the first recent change in usage, it uses the average since the start of this allowance window, inferred from the next reset. Time spent idle counts.
- **Smart** treats the window average as ongoing usage. It divides any extra usage above that average among active tasks in proportion to their recent new tokens per minute. It stops counting each task’s share at its estimated finish and keeps counting work without an estimate. If the allowance runs out first, it shows that earlier time. When measured work finishes and the allowance stays unchanged, Smart can use the average for up to 20 minutes. The split is an approximation because the account reports only overall usage.
- **Amber time** marks an early estimate based on less than 20 minutes of recent readings. Once usage moves, the estimate blends the recent pace with the average for this window. The average's contribution fades to zero at 20 minutes. If the last 20 minutes show no change, the meter looks back up to two hours, then uses the window average if available. Hover or click to see which rate is in use. Estimates can change quickly because the account reports usage in percentage steps.
- **Full** means the account reports 100% left. **Measuring** means the meter lacks both a usable start time and a recent drop. If the next reset comes before the projected time to empty, the widget still displays the duration at this pace and flags the earlier reset in the panel.
- **Red number** matches **Active on this PC**. It counts open Codex chats, agents, reviews and tasks plus Skydive once when running. It hides at zero or when Codex activity is unavailable. The count includes work that may be waiting. Use the token bars to see recent AI usage. The compact meter checks the count every two seconds. While work is active, it samples local token reports for Smart about every 15 seconds and when the count changes, without loading chat titles or parent names.
- **Time and tokens left per task** appear in the expanded panel for Codex turns with recent new tokens and at least 10 seconds elapsed. The meter looks at up to 3,000 recent completions on this account. It requires at least eight turns of the same kind that lasted longer than the current turn has run so far. It prefers the same thread, then the same model. The range covers the middle half of those remaining times. The median time multiplied by the current new-token rate gives a rough estimate of tokens still to come. A wait or change of pace can move the result outside that range. The estimate covers only the current turn.
- **Active on this PC** refreshes every two seconds while open. It shows local Codex chats, agents, reviews, and tasks whose newest turn is still in progress with activity within ten minutes. A task can be waiting for a tool or input. **AI 5s ago** means a token report was recorded five seconds ago. **Open** or **Quiet** means no matching recent report was found. Hover over a name to see its full label and activity time. This cannot measure instantaneous compute, individual quota costs, or activity that is only on another device.
- **New tokens · last 60s** compares the open tasks on this PC. Each bar and percentage shows that task’s share of the new tokens reported for the current turns in the past minute. A single reporting task can show 100% even if it only used a few tokens. The count includes uncached input and output. Hover over the row for the breakdown. Cached input is listed separately. The cost of a token varies, so use these shares to compare activity. Your weekly or five-hour allowance is measured separately.
- **—** in place of a count means the local record is missing or incomplete. **0** means no new tokens were reported in the measured minute. If some tasks have no counts, the total shows how many tasks contributed. Skydive microphone status does not contribute to token totals.

## Skydive

The pinned Skydive row reports the desktop app's state in your current Windows session. It works independently of the account connection. The count includes Skydive once while running. The time below its name is when the app started, which may be earlier than its most recent task.

- **Listening** and the amber microphone in the compact widget mean Windows reports an active microphone stream belonging to the Skydive process. This can include silence or a muted mic. It cannot confirm that speech is being interpreted or that a particular task is using quota.
- **Mic idle** means the app is running and Windows detected no active capture stream for it. It may still be working on a typed instruction.
- **Mic unknown** means the app is running but the microphone state could not be verified. **Status unavailable** means the process check was inconclusive. **Not running** means the monitor found no matching app process.

The widget checks about every four seconds while collapsed, every two seconds while expanded, and on demand when opened or refreshed. Very short sessions can fall between checks. It verifies the installed OpenAI package and Skydive executable, then reads [Windows audio session state](https://learn.microsoft.com/en-us/windows/win32/api/audiopolicy/nf-audiopolicy-iaudiosessioncontrol-getstate) and [process attribution](https://learn.microsoft.com/en-us/windows/win32/api/audiopolicy/nf-audiopolicy-iaudiosessioncontrol2-getprocessid) on capture devices. It never starts Skydive, opens a recording stream, reads audio samples, or inspects Skydive task content.

## Local data and requirements

Weekly Meter uses the signed-in Codex client on this computer. It also recognizes the default global npm installation under `%APPDATA%\npm`. Skydive detection needs the Windows desktop package. Codex handles its own sign-in. The widget does not request passwords, start AI turns, send local chats anywhere, or include an account.

Only local chat records matching the signed-in account are displayed. If the client cannot identify that account, the chat list stays hidden. The Skydive row reflects the current Windows session.

The local view uses Windows SQLite read-only access to Codex's turn and thread metadata. It also inspects a bounded portion of local session files for time-stamped token and quota events. Recent usage measurements stay in memory. The widget saves no transcript. Codex's local storage format can change with updates. Missing history means a fresh measuring period, and an unavailable activity database leaves the account meter usable.

## Build

With the .NET 10 SDK on Windows, run `dotnet publish WeeklyMeter/WeeklyMeter.csproj -c Release` from the repository root. The single executable appears in `WeeklyMeter/bin/Release/net10.0-windows/win-x64/publish`. The release includes the .NET and Windows Desktop runtimes. Their [licenses and notices](notices/) are embedded in the executable.

To run the synthetic tests, enter each of the folders `rate-tests`, `reset-tests`, `activity-tests`, `usage-tests`, `release-tests`, and `skydive-tests` and run `dotnet run`. In `activity-tests`, first run `python fixtures.py` to refresh the test timestamps. The fixtures use local test folders. The optional `dotnet run -- --live` in `skydive-tests` checks the local process and microphone state.

## Publishing updates

Update the version and the short **What’s new** text in `WeeklyMeter/Meter.Updates.cs` for each release. The notes ship in the signed executable.

Only the release publisher needs `publish-release`. The Windows user key store on the publishing machine holds a non-exportable P-256 signing key. Only its public verification key is embedded in the app. Publish a stable `vMAJOR.MINOR.PATCH` release with **WeeklyMeter.exe** and **WeeklyMeter.exe.sig** together. Before publishing, check the binary and run `dotnet run --project publish-release -- sign <path-to-WeeklyMeter.exe> <expected-SHA256> <ReleaseKey>` with the pinned public key in `WeeklyMeter/Meter.Updates.cs`.

For a separate distribution, change the repository in `ReleaseClient.cs`, run `dotnet run --project publish-release -- init` on the publisher's PC and set the resulting public key before building. Retain access to the original Windows profile. A new key requires a transition release signed with the old key or a manual download.
