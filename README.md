# Codex Vault Sync

A Windows x64 tray app that exports local Codex chats to Markdown, builds an Obsidian library and uses a private Syncthing profile to share conversations with your own computers. No API key or Obsidian Sync subscription is needed.

## Set up each PC

1. Install a current Codex desktop app or native Codex CLI and sign in. The executable needs the Codex App Server with paginated history support. If you use a custom CODEX_HOME, make it available to apps started at sign-in.
2. Extract the entire ZIP to a temporary folder. Run **Install.cmd**. It uses WinGet for missing dependencies, installs the executable under your local Programs folder and creates a Start menu shortcut. This local build is unsigned. You can also install Obsidian and Syncthing 2 separately, then run CodexVaultSync.exe from a permanent folder.
3. Choose a dedicated, empty local folder for each PC. The default is **%USERPROFILE%\Codex Vault**. Keep it outside Git and other sync services. Leave the startup and skill boxes checked to enable background export and Codex retrieval. Click **Start automatic export**.
4. In Obsidian, use **Open folder as vault** on the chosen folder. When the first import finishes, open **Codex Library**. The app's **Open in Obsidian** button jumps to this index once the vault is registered.
5. In Codex Vault Sync, use **Copy ID** on PC A. Paste this into **Other PC’s device ID** on PC B, press **Add PC** and verify the ID before approving it. Repeat in the opposite direction. Use the IDs shown in this app, which manages its own Syncthing identity. Keep both apps running. Wait for **1 of 1 connected**, then check that the other PC's directory arrives under Conversations. Repeat for additional PCs.

Only install the app package on another PC. Never copy its local app data, device keys, or the .codex directory. Each computer must generate its own identity. The only shared folder is Conversations. The library index, Obsidian configuration, skills, credentials and app state stay local. Keep personal notes outside Conversations.

## Use the archive in Codex

Keep **Search for relevant context at the start of new chats** checked. This installs a short instruction in the active personal AGENTS.md or AGENTS.override.md in your Codex home. The app adds the instruction only to the user profile. Project files stay untouched. For an existing installation, turn the option on after updating. Open a new chat and try asking

> Where did we leave off with the irrigation controller? Check what remains against this checkout.

Codex is instructed to run one read-only local search using a few keywords from your first message. It prioritizes the current project, checks titles and message text, and returns up to three matching note references with line numbers. The lookup skips the current chat when its ID is available. A request to continue without a topic looks up recent chats for this project. Codex checks excerpts only when useful. The command does not send the search to a separate external service. Retrieved information can become part of the current Codex chat.

This uses normal Codex instructions. The model runs the lookup, so a search is not guaranteed if the client, project guidance, permissions or user request prevent it. To skip a specific search, ask Codex to ignore prior chats. To switch back to manual lookup, clear the automatic option and keep the skill enabled. You can still request $codex-vault explicitly. Restart Codex if a new chat does not pick up the updated settings.

Synced transcripts are historical reference material. Live threads, Git changes, attachments and open processes stay on their original computers. Verify current project state before continuing old work.

## Operation and privacy

- On launch and two minutes after each completed run, the app checks saved local conversations visible to the current Codex account. It reads active and archived threads across providers. Other PCs must run their own exporter. Deleted, cloud-only and ephemeral chats are unavailable. Spawned subagent logs are excluded.
- Each note contains visible user and assistant text, including progress messages, UTC turn times where available, title, project and device. Raw commands returned by tools, internal reasoning and embedded attachments are omitted. Message text uses literal Markdown fences so that copied embeds stay inactive. The app does not redact secrets from messages or titles.
- Notes are plaintext files. Only approve devices trusted with **all** exported messages, past and future. Anyone with file access can read them. Using different Codex accounts in the same Windows profile can accumulate both histories in one vault. Syncthing permits paired devices to change shared files. Standard Syncthing discovery and relays may be used after pairing.
- Each PC writes a separate subtree. The generated index uses the most recently updated copy of a given thread ID. The same thread may have a physical note on both PCs. Incoming changes appear in the local index on the next successful check. **Connected** indicates a peer connection. Inspect the notes to verify completion.
- Deleting a Codex chat won't delete the exported copy. Missing local notes can be recreated. Keep your own edits separate. If an edited note blocks an update, save it outside Conversations, move the original out, then export again. Syncthing is bidirectional and propagates deletions. Keep separate backups.
- Closing the dashboard hides it. **Pause exports** pauses local exports only. Use **Quit** in the tray to stop the app and its managed Syncthing process. Remove a peer on both PCs to disconnect it. Existing copies remain on each device.
- Settings, progress and the private Syncthing home live under **%LOCALAPPDATA%\CodexVaultSync**. The status file lists failures by thread ID. The optional skill is installed in the Codex home under skills\codex-vault. Disabling it removes this helper. Codex's normal filesystem permissions continue to apply.

## Troubleshooting

- If the app can't find Codex, update the desktop app or put a native codex.exe on PATH and restart the app. A Windows package install is detected automatically. For Syncthing, use the WinGet package Syncthing.Syncthing or a native syncthing.exe on PATH.
- If the other PC stays offline, verify the ID on both sides, keep both awake and online, and check that your network permits Syncthing. An unrelated standalone Syncthing process uses a different profile. Do not create another share targeting this vault.
- To update, quit the tray app and run the new installer. To uninstall, clear the automatic search, skill and startup options in the dashboard, remove any peers on both ends, quit, then remove the app folder and Start menu shortcut. The vault and local settings remain unless removed separately.
- For a single export, quit the tray app first and run CodexVaultSync.exe --once. This creates the default local vault if no settings exist. Exit codes are 0 for success, 1 for startup or export failure, 2 for individual chat errors and 3 for an already running instance.

## Build and verify

Open **app/CodexVaultSync.csproj** for the Windows WPF app. Its source, XAML, icon and icon generator live in app. The codex-vault directory holds the embedded skill template. Tests and distribution scripts run from the repository root.

On Windows with the .NET 10 SDK, run **Build.ps1** from the project folder to build a self-contained executable and ZIP in dist. The tests use synthetic inputs. Run the optional Syncthing test with a locally installed Syncthing 2 binary. It creates temporary profiles with loopback-only connections, sends fixture notes in both directions, restarts a profile and removes the pairing.

~~~powershell
dotnet run --project tests\VaultTests.csproj -- --sync
~~~

The exporter uses the [Codex App Server](https://learn.chatgpt.com/docs/app-server) over standard input/output. The pairing interface uses [Syncthing's REST API](https://docs.syncthing.net/rest/config.html) on loopback. See [Obsidian vault setup](https://obsidian.md/help/vault) for first-time registration.

