# Discord mod support ticket bot

A .NET 10 Discord bot for a private gaming or modding community. Members submit a support form, get one private ticket channel, and can share logs or screenshots. Staff can claim the ticket and close it with a resolution. The bot saves a local text transcript and leaves the Discord channel in place as read-only.

## Set up your private Discord server

1. Create a fresh application in the [Discord Developer Portal](https://discord.com/developers/applications). On **Bot**, enable **Message Content Intent** for transcripts. Copy the bot token when you're ready to run the bot. Leave **Interactions Endpoint URL** empty for Gateway delivery.
2. On **Installation**, configure **Guild Install** with the `bot` and `applications.commands` scopes. Give the bot **View Channels**, **Send Messages**, **Read Message History**, **Manage Channels**, **Manage Roles**, **Attach Files**, and **Embed Links**. Use the install link to add it to your private server.
3. Create a dedicated **Ticket Staff** role and a **Tickets** category. Give Ticket Staff to the people who should handle tickets. Make sure the bot can view and manage channels and permissions in the category. Pick a separate text channel where members can see the support panel and where the bot can send messages and embeds.
4. Turn on **Developer Mode** under **User Settings → Advanced**. Copy the **server ID**, **Ticket Staff role ID**, and **Tickets category ID**. Copy `bot-settings.example.json` to `bot-settings.json` and paste those IDs in the matching fields. Keep them as JSON numbers. The bot token goes into the launch prompt.

## Run from PowerShell

```powershell
Set-Location 'C:/Users/dogis/ai-workspace/projects/discord-ticket-bot'
Copy-Item -LiteralPath .\bot-settings.example.json -Destination .\bot-settings.json
notepad .\bot-settings.json
```

Save the three IDs, then launch:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Start-Bot.ps1
```

The script checks the settings, builds the project, and prompts for the token with hidden input. It sets the token in the bot's process environment. If your shell already supplies `DISCORD_BOT_TOKEN`, run `dotnet run` directly from this folder. **Ctrl+C** stops the bot.

## Test the buyer workflow

1. When the console says **Ready**, run `/ticket-panel` in your chosen text channel as a user with **Manage Server**.
2. From a regular member account without Ticket Staff, click **Open Ticket** and submit a summary, the game/mod versions, and reproduction steps. That member should be able to post in the ticket. A second submission should point to the existing ticket.
3. From an unrelated non-admin member account, confirm the ticket is hidden. From the opener's account, confirm the staff buttons are denied. Discord server administrators can see private channels.
4. From a staff account, click **Claim**. Restart the bot and try to claim again. The original claim should persist.
5. Add a test message, then click **Close & Save Transcript** as staff and enter a resolution. Check `data/transcripts/ticket-<channel-id>.txt`. Confirm the channel is read-only for ordinary members and the opener can submit a new ticket.

## Storage and recovery

- Ownership, claim, and status are stored in a bot-managed Discord channel topic. Keep that topic and category intact. The bot is configured for one server and one running process.
- The closing action makes the channel read-only for regular members and staff. If writing the transcript fails, retry Close. Staff can run `/ticket-controls` inside an open or partially closed ticket to restore the buttons.
- Transcripts include the latest 1,000 messages, the form details, and attachment filenames. The bot saves them on this PC. Discord keeps the attachment files in the original channel.
- If startup stops at Discord Gateway login, recheck **Message Content Intent** and the token. If a channel operation returns HTTP 403, check the bot's configured permissions and channel overrides.

[Discord installation guide](https://docs.discord.com/developers/quick-start/getting-started) · [Discord Gateway](https://docs.discord.com/developers/events/gateway)
