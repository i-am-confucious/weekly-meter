# Weekly Meter

An always-on-top Windows widget for weekly Codex usage, estimated time remaining, local chat activity, and Skydive microphone status.

<img src="widget.png" width="216" height="58" alt="Example showing 64% left and an estimated 32 hours remaining">

**[Download WeeklyMeter.exe for Windows x64](https://github.com/i-am-confucious/weekly-meter/releases/latest/download/WeeklyMeter.exe)** · [Release notes and checksum](https://github.com/i-am-confucious/weekly-meter/releases/latest)

1. Open the ChatGPT desktop app with Codex and sign in on this PC with your own account. A seven-day allowance must be available for the percentage to appear.
2. Save **WeeklyMeter.exe** in a folder you plan to keep and run it. The Windows x64 build includes .NET. The executable is unsigned.
3. Drag the widget to move it. Click it for usage details and activity. Click outside the panel or use × to collapse it. Running the executable again opens the panel.

**Start with Windows** is optional and initially off. If enabled, the widget registers the current executable under the current user's Windows Run key. Disable it before moving or deleting the file. **Exit** stops the widget and its private Codex client. The only local preferences are that optional startup entry and the position saved after a drag in `%LOCALAPPDATA%\WeeklyMeter\position.txt`.

## Reading the display

- **Percentage left** comes from the signed-in Codex account's seven-day window. The widget uses [Codex App Server](https://developers.openai.com/codex/app-server/) with a private standard input/output connection. It reads the account on launch, about every 30 seconds while connected, on relevant change notifications, and when you refresh. A failed refresh marks the last reading as stale. A past reset invalidates it.
- **≈ time** estimates how long the remaining quota would last at the recent account-wide pace. The widget divides the remaining percentage by the percentage points used per hour. It uses the earliest available reading within two hours and the latest reading for the same account and reset. Idle time counts. It needs at least 15 minutes of history and a measurable decrease. Whole percentage steps and bursts can make the projection change quickly. The reset time is independent and uses Windows local time.
- **Measuring** means the sample is short. **Steady** means no measurable drop. **Reset first** means a reset is scheduled before projected depletion.
- **Active on this PC** refreshes every two seconds while open. It shows local Codex chats, agents, reviews, and tasks whose newest turn is still in progress with activity within ten minutes. A task can be waiting for a tool or input. **AI 5s ago** means a token report was recorded five seconds ago. **Open** or **Quiet** means no matching recent report was found. Hover over a name to see its full label and activity time. This cannot measure instantaneous compute, individual quota costs, or activity that is only on another device.

## Skydive

The pinned Skydive row reports the desktop app's state in your current Windows session. It works independently of the account connection. The count includes Skydive once while running. The time below its name is when the app started, which may be earlier than its most recent task.

- **Listening** and the amber microphone in the compact widget mean Windows reports an active microphone stream belonging to the Skydive process. This can include silence or a muted mic. It cannot confirm that speech is being interpreted or that a particular task is using quota.
- **Mic idle** means the app is running and Windows detected no active capture stream for it. It may still be working on a typed instruction.
- **Mic unknown** means the app is running but the microphone state could not be verified. **Status unavailable** means the process check was inconclusive. **Not running** means the monitor found no matching app process.

The widget checks about every four seconds while collapsed, every two seconds while expanded, and on demand when opened or refreshed. Very short sessions can fall between checks. It verifies the installed OpenAI package and Skydive executable, then reads [Windows audio session state](https://learn.microsoft.com/en-us/windows/win32/api/audiopolicy/nf-audiopolicy-iaudiosessioncontrol-getstate) and [process attribution](https://learn.microsoft.com/en-us/windows/win32/api/audiopolicy/nf-audiopolicy-iaudiosessioncontrol2-getprocessid) on capture devices. It never starts Skydive, opens a recording stream, reads audio samples, or inspects Skydive task content.

## Local data and requirements

Weekly Meter uses the signed-in Codex client on this computer. It also recognizes the default global npm installation under `%APPDATA%\npm`. Skydive detection needs the Windows desktop package. Codex handles its own sign-in. The widget does not request passwords, start AI turns, send local chats anywhere, or include an account.

Only local chat records matching the signed-in account are displayed. If the client cannot identify that account, the chat list stays hidden. The Skydive row reflects the current Windows session.

The local view uses Windows SQLite read-only access to Codex's turn and thread metadata. It also inspects a bounded portion of local session files for time-stamped token and quota events. Only recent usage measurements are kept in memory. No transcript or account data is written by the widget. Codex's local storage format can change with updates. Missing history means a fresh measuring period, and an unavailable activity database leaves the account meter usable.

## Build

With the .NET 10 SDK on Windows, run `dotnet publish WeeklyMeter/WeeklyMeter.csproj -c Release` from the repository root. The single executable appears in `WeeklyMeter/bin/Release/net10.0-windows/win-x64/publish`. The release includes the .NET and Windows Desktop runtimes. Their [licenses and notices](notices/) are embedded in the executable.

To run the synthetic tests, enter each of the folders `rate-tests`, `activity-tests`, `usage-tests`, and `skydive-tests` and run `dotnet run`. In `activity-tests`, first run `python fixtures.py` to refresh the test timestamps. The fixtures use local test folders. The optional `dotnet run -- --live` in `skydive-tests` checks the local process and microphone state.
