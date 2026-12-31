using Discord;
using Discord.Net;
using Discord.WebSocket;
using System.Text;
using System.Text.RegularExpressions;

internal sealed class TicketBot(DiscordSocketClient client, BotSettings settings, string transcriptDirectory)
{
    private const string PanelCommand = "ticket-panel";
    private const string ControlsCommand = "ticket-controls";
    private const string OpenButton = "mod-support:open";
    private const string OpenForm = "mod-support:open-form";
    private const string ClaimButton = "mod-support:claim";
    private const string CloseButton = "mod-support:close";
    private const string CloseForm = "mod-support:close-form";
    private const int TranscriptLimit = 1_000;

    private static readonly Regex NonAlphanumeric = new(@"[^a-z0-9-]", RegexOptions.Compiled);

    private static readonly ChannelPermission Read = ChannelPermission.ViewChannel | ChannelPermission.ReadMessageHistory;
    private static readonly ChannelPermission Write = ChannelPermission.SendMessages | ChannelPermission.AttachFiles
        | ChannelPermission.EmbedLinks;
    private static readonly ChannelPermission ThreadAccess = ChannelPermission.CreatePublicThreads
        | ChannelPermission.CreatePrivateThreads | ChannelPermission.SendMessagesInThreads;

    private readonly SemaphoreSlim mutations = new(1, 1);
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int initializationStarted;

    public Task Ready => ready.Task;

    public void Attach()
    {
        client.Log += message =>
        {
            Console.WriteLine($"[{message.Severity}] {message.Source}: {message.Message}");
            return Task.CompletedTask;
        };

        client.Ready += () =>
        {
            if (Interlocked.Exchange(ref initializationStarted, 1) == 0)
                _ = Task.Run(InitializeAsync);
            return Task.CompletedTask;
        };

        client.InteractionCreated += interaction =>
        {
            // Keep Discord's gateway dispatcher free while a handler makes REST calls.
            _ = Task.Run(() => HandleInteractionAsync(interaction));
            return Task.CompletedTask;
        };
    }

    private async Task InitializeAsync()
    {
        try
        {
            var guild = client.GetGuild(settings.GuildId)
                ?? throw new InvalidOperationException("The bot is not in the configured server. Check GuildId and Guild Install.");
            var role = guild.GetRole(settings.StaffRoleId)
                ?? throw new InvalidOperationException("StaffRoleId is not a role in the configured server.");
            var category = guild.GetCategoryChannel(settings.TicketCategoryId)
                ?? throw new InvalidOperationException("TicketCategoryId is not a category in the configured server.");

            var permissions = guild.CurrentUser.GetPermissions(category);
            if (!permissions.ViewChannel || !permissions.ManageChannel || !permissions.ManageRoles)
                throw new InvalidOperationException("The bot needs View Channel, Manage Channels, and Manage Roles in the ticket category.");
            var guildPermissions = guild.CurrentUser.GuildPermissions;
            if (!guildPermissions.SendMessages || !guildPermissions.ReadMessageHistory
                || !guildPermissions.AttachFiles || !guildPermissions.EmbedLinks)
                throw new InvalidOperationException("Give the bot Send Messages, Read Message History, Attach Files, and Embed Links at the server level.");

            Directory.CreateDirectory(transcriptDirectory);
            await guild.CreateApplicationCommandAsync(new SlashCommandBuilder()
                .WithName(PanelCommand)
                .WithDescription("Post the private mod-support ticket panel.")
                .WithDefaultMemberPermissions(GuildPermission.ManageGuild)
                .Build());
            await guild.CreateApplicationCommandAsync(new SlashCommandBuilder()
                .WithName(ControlsCommand)
                .WithDescription("Post fresh staff controls in this ticket.")
                .Build());

            Console.WriteLine($"Ready in {guild.Name} | staff: {role.Name} | ticket category: {category.Name}");
            Console.WriteLine("Run /ticket-panel in a channel where members can see it.");
            ready.TrySetResult();
        }
        catch (Exception error)
        {
            ready.TrySetException(error);
        }
    }

    private async Task HandleInteractionAsync(SocketInteraction interaction)
    {
        if (interaction.GuildId != settings.GuildId)
            return;

        try
        {
            switch (interaction)
            {
                case SocketSlashCommand command when command.Data.Name == PanelCommand:
                    await PostPanelAsync(command);
                    break;
                case SocketSlashCommand command when command.Data.Name == ControlsCommand:
                    await RunStaffActionAsync(command, PostFreshControlsAsync);
                    break;
                case SocketMessageComponent button when button.Data.CustomId == OpenButton:
                    await button.RespondWithModalAsync(BuildOpenForm());
                    break;
                case SocketModal modal when modal.Data.CustomId == OpenForm:
                    await OpenTicketAsync(modal);
                    break;
                case SocketMessageComponent button when button.Data.CustomId == ClaimButton:
                    await RunStaffActionAsync(button, ClaimTicketAsync);
                    break;
                case SocketMessageComponent button when button.Data.CustomId == CloseButton:
                    if (!IsStaff(button.User))
                    {
                        await ReplyAsync(button, "Only ticket staff can close tickets.");
                        break;
                    }

                    await button.RespondWithModalAsync(new ModalBuilder()
                        .WithTitle("Close support ticket")
                        .WithCustomId(CloseForm)
                        .AddTextInput("Resolution", "resolution", TextInputStyle.Paragraph, maxLength: 500)
                        .Build());
                    break;
                case SocketModal modal when modal.Data.CustomId == CloseForm:
                    await RunStaffActionAsync(modal, (interaction, channel, state) =>
                        CloseTicketAsync(interaction, channel, state, Field(modal, "resolution")));
                    break;
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error is HttpException http
                ? $"Discord request failed for interaction {interaction.Id}: HTTP {(int)http.HttpCode}, Discord code {http.DiscordCode}."
                : $"Interaction {interaction.Id} failed: {error.GetType().Name}.");

            try
            {
                await ReplyAsync(interaction, "The action could not finish. Check the bot console, then retry.");
            }
            catch (Exception replyError)
            {
                Console.Error.WriteLine($"Could not reply to interaction {interaction.Id}: {replyError.GetType().Name}.");
            }
        }
    }

    private static string SanitizeChannelName(string username)
    {
        var slug = NonAlphanumeric.Replace(username.ToLowerInvariant(), "-").Trim('-');
        if (slug.Length == 0) slug = "user";
        if (slug.Length > 20) slug = slug[..20].TrimEnd('-');
        return $"ticket-{slug}";
    }

    private static Modal BuildOpenForm() => new ModalBuilder()
        .WithTitle("Open a mod support ticket")
        .WithCustomId(OpenForm)
        .AddTextInput("Short summary", "summary", maxLength: 100)
        .AddTextInput("Game and mod versions", "versions", maxLength: 100)
        .AddTextInput("Steps to reproduce and what happened", "details", TextInputStyle.Paragraph, maxLength: 1_000)
        .Build();

    private static string Field(SocketModal modal, string id) =>
        modal.Data.Components.FirstOrDefault(field => field.CustomId == id)?.Value.Trim() ?? string.Empty;

    private bool IsStaff(IUser user) => user is IGuildUser member
        && (member.GuildPermissions.Administrator || member.RoleIds.Contains(settings.StaffRoleId));

    private async Task PostPanelAsync(SocketSlashCommand command)
    {
        if (command.User is not IGuildUser member || !member.GuildPermissions.ManageGuild)
        {
            await ReplyAsync(command, "You need Manage Server to publish the support panel.");
            return;
        }

        if (command.Channel is not SocketTextChannel channel
            || channel.CategoryId == settings.TicketCategoryId)
        {
            await ReplyAsync(command, "Run this in a regular text channel outside the ticket category.");
            return;
        }

        await command.DeferAsync(ephemeral: true);
        await channel.SendMessageAsync(
            embed: new EmbedBuilder()
                .WithTitle("Mod Support")
                .WithDescription(
                    "Having trouble or found a bug?\n\n"
                    + "Click the button below to open a **private ticket**. "
                    + "You'll be asked for the game/mod versions and steps to reproduce the issue. "
                    + "A staff member will follow up in your ticket channel.")
                .WithColor(Color.Teal)
                .Build(),
            components: new ComponentBuilder()
                .WithButton("Open Ticket", OpenButton, ButtonStyle.Primary, emote: new Emoji("\uD83C\uDFAB"))
                .Build(),
            allowedMentions: AllowedMentions.None);
        await ReplyAsync(command, "Support panel posted.");
    }

    private async Task OpenTicketAsync(SocketModal modal)
    {
        string summary = Field(modal, "summary");
        string versions = Field(modal, "versions");
        string details = Field(modal, "details");
        if (summary.Length == 0 || versions.Length == 0 || details.Length == 0)
        {
            await ReplyAsync(modal, "Fill in the summary, versions, and reproduction steps, then try again.");
            return;
        }

        await modal.DeferLoadingAsync(ephemeral: true);
        await mutations.WaitAsync();
        try
        {
            var guild = await client.Rest.GetGuildAsync(settings.GuildId);
            var channels = await guild.GetTextChannelsAsync();
            var existing = channels.FirstOrDefault(channel => channel.CategoryId == settings.TicketCategoryId
                && TicketState.FromTopic(channel.Topic) is { } state
                && state.OwnerId == modal.User.Id && state.Status != TicketStatus.Closed);
            if (existing is not null)
            {
                await ReplyAsync(modal, $"You already have a ticket: <#{existing.Id}>.");
                return;
            }

            var ticket = new TicketState(modal.User.Id, 0, TicketStatus.Open);
            var channelName = SanitizeChannelName(modal.User.Username);
            var channel = await guild.CreateTextChannelAsync(channelName, properties =>
            {
                properties.CategoryId = settings.TicketCategoryId;
                properties.Topic = ticket.ToTopic();
                properties.PermissionOverwrites = BuildOverwrites(ticket.OwnerId, closed: false);
            });

            await channel.SendMessageAsync(
                text: $"<@{ticket.OwnerId}> opened a ticket. Staff can claim or close below.",
                embed: new EmbedBuilder()
                    .WithTitle("Support Request")
                    .AddField("Summary", summary)
                    .AddField("Game & mod versions", versions)
                    .AddField("Steps to reproduce", details)
                    .WithColor(Color.Teal)
                    .WithFooter($"Ticket opened by {modal.User.Username}")
                    .WithCurrentTimestamp()
                    .Build(),
                components: BuildStaffControls(canClaim: true),
                allowedMentions: AllowedMentions.None);
            await ReplyAsync(modal, $"Ticket opened: <#{channel.Id}>.");
        }
        finally
        {
            mutations.Release();
        }
    }

    internal static Overwrite[] TicketOverwrites(ulong guildId, ulong staffRoleId, ulong botId, ulong ownerId, bool closed)
    {
        var staffAllow = Read | (closed ? 0 : Write);
        var limited = ThreadAccess | (closed ? Write : 0);

        return
        [
            new(guildId, PermissionTarget.Role, new OverwritePermissions(0, (ulong)(ChannelPermission.ViewChannel | ThreadAccess))),
            new(staffRoleId, PermissionTarget.Role, new OverwritePermissions((ulong)staffAllow, (ulong)limited)),
            new(botId, PermissionTarget.User, new OverwritePermissions((ulong)(Read | Write), 0)),
            new(ownerId, PermissionTarget.User, new OverwritePermissions((ulong)staffAllow, (ulong)limited))
        ];
    }

    private Overwrite[] BuildOverwrites(ulong ownerId, bool closed) =>
        TicketOverwrites(settings.GuildId, settings.StaffRoleId, client.CurrentUser.Id, ownerId, closed);

    private static MessageComponent BuildStaffControls(bool canClaim) => new ComponentBuilder()
        .WithButton("Claim", ClaimButton, ButtonStyle.Primary, disabled: !canClaim)
        .WithButton("Close & Save Transcript", CloseButton, ButtonStyle.Danger)
        .Build();

    private async Task RunStaffActionAsync(
        SocketInteraction interaction, Func<SocketInteraction, ITextChannel, TicketState, Task> action)
    {
        if (!IsStaff(interaction.User))
        {
            await ReplyAsync(interaction, "Only ticket staff can do that.");
            return;
        }

        await (interaction switch
        {
            SocketMessageComponent component => component.DeferLoadingAsync(ephemeral: true),
            SocketModal modal => modal.DeferLoadingAsync(ephemeral: true),
            _ => interaction.DeferAsync(ephemeral: true)
        });
        await mutations.WaitAsync();
        try
        {
            if (interaction.ChannelId is not ulong channelId
                || await client.Rest.GetChannelAsync(channelId) is not ITextChannel channel
                || channel.GuildId != settings.GuildId
                || channel.CategoryId != settings.TicketCategoryId
                || TicketState.FromTopic(channel.Topic) is not { } state)
            {
                await ReplyAsync(interaction, "Use this action inside a managed ticket channel.");
                return;
            }

            await action(interaction, channel, state);
        }
        finally
        {
            mutations.Release();
        }
    }

    private static async Task PostFreshControlsAsync(SocketInteraction interaction, ITextChannel channel, TicketState state)
    {
        if (state.Status == TicketStatus.Closed)
        {
            await ReplyAsync(interaction, "This ticket is closed.");
            return;
        }

        bool unclaimed = state is { Status: TicketStatus.Open, ClaimedBy: 0 };
        var embed = new EmbedBuilder()
            .WithTitle("Staff Controls")
            .WithDescription(unclaimed
                ? "This ticket is **open** and unassigned."
                : $"Claimed by <@{state.ClaimedBy}>.")
            .WithColor(unclaimed ? Color.Teal : Color.Gold)
            .Build();

        await channel.SendMessageAsync(embed: embed,
            components: BuildStaffControls(unclaimed),
            allowedMentions: AllowedMentions.None);
        await ReplyAsync(interaction, "Posted fresh staff controls.");
    }

    private static async Task ClaimTicketAsync(SocketInteraction interaction, ITextChannel channel, TicketState state)
    {
        if (state.Status != TicketStatus.Open)
        {
            await ReplyAsync(interaction, "This ticket is closing or already closed.");
            return;
        }

        if (state.ClaimedBy != 0)
        {
            await ReplyAsync(interaction, $"Already claimed by <@{state.ClaimedBy}>.");
            return;
        }

        var claimed = state with { ClaimedBy = interaction.User.Id };
        await channel.ModifyAsync(properties => properties.Topic = claimed.ToTopic());
        await channel.SendMessageAsync(
            embed: new EmbedBuilder()
                .WithDescription($"Claimed by <@{claimed.ClaimedBy}>")
                .WithColor(Color.Gold)
                .WithCurrentTimestamp()
                .Build(),
            allowedMentions: AllowedMentions.None);
        await ReplyAsync(interaction, "Ticket claimed.");
    }

    private async Task CloseTicketAsync(SocketInteraction interaction, ITextChannel channel, TicketState state, string resolution)
    {
        if (state.Status == TicketStatus.Closed)
        {
            await ReplyAsync(interaction, "This ticket is already closed.");
            return;
        }

        if (resolution.Length == 0)
        {
            await ReplyAsync(interaction, "Enter a resolution, then try again.");
            return;
        }

        if (state.Status == TicketStatus.Open)
        {
            var closing = state with { Status = TicketStatus.Closing };
            await channel.ModifyAsync(properties =>
            {
                properties.Topic = closing.ToTopic();
                properties.PermissionOverwrites = BuildOverwrites(state.OwnerId, closed: true);
            });
        }

        var messages = await channel.GetMessagesAsync(TranscriptLimit + 1).FlattenAsync();
        await WriteTranscriptAsync(channel, state, interaction.User.Id, resolution, messages);

        await channel.ModifyAsync(properties =>
        {
            properties.Topic = (state with { Status = TicketStatus.Closed }).ToTopic();
            properties.Name = $"closed-{channel.Id}";
        });

        await channel.SendMessageAsync(
            embed: new EmbedBuilder()
                .WithTitle("Ticket Closed")
                .AddField("Resolution", resolution)
                .WithFooter($"Closed by {interaction.User.Username}")
                .WithColor(Color.DarkRed)
                .WithCurrentTimestamp()
                .Build(),
            allowedMentions: AllowedMentions.None);
        await ReplyAsync(interaction, $"Ticket closed. Transcript saved on the host as `ticket-{channel.Id}.txt`.");
    }

    private async Task WriteTranscriptAsync(
        ITextChannel channel, TicketState state, ulong closedBy, string resolution, IEnumerable<IMessage> messages)
    {
        var ordered = messages.OrderBy(message => message.Id).ToArray();
        int total = ordered.Length;
        var window = total > TranscriptLimit ? ordered[^TranscriptLimit..] : ordered;

        var output = new StringBuilder()
            .AppendLine($"Ticket channel: {channel.Id}")
            .AppendLine($"Opened by: {state.OwnerId}")
            .AppendLine($"Claimed by: {(state.ClaimedBy == 0 ? "Unassigned" : state.ClaimedBy.ToString())}")
            .AppendLine($"Closed by: {closedBy} at {DateTimeOffset.UtcNow:O}")
            .AppendLine($"Resolution: {resolution}")
            .AppendLine();

        if (total > TranscriptLimit)
            output.AppendLine($"Only the latest {TranscriptLimit} of {total} messages are included.").AppendLine();

        foreach (var message in window)
        {
            output.AppendLine($"[{message.Timestamp:O}] {message.Author.Username} ({message.Author.Id})");
            if (!string.IsNullOrEmpty(message.Content))
                output.AppendLine(message.Content);
            foreach (var embed in message.Embeds)
            {
                if (!string.IsNullOrEmpty(embed.Title))
                    output.AppendLine(embed.Title);
                if (!string.IsNullOrEmpty(embed.Description))
                    output.AppendLine(embed.Description);
                foreach (var field in embed.Fields)
                    output.AppendLine($"{field.Name}: {field.Value}");
            }
            foreach (var attachment in message.Attachments)
                output.AppendLine($"Attachment: {attachment.Filename} ({attachment.Size} bytes)");
            output.AppendLine();
        }

        string destination = Path.Combine(transcriptDirectory, $"ticket-{channel.Id}.txt");
        string temporary = destination + ".tmp";
        await File.WriteAllTextAsync(temporary, output.ToString(), new UTF8Encoding(false));
        File.Move(temporary, destination, overwrite: true);
    }

    private static async Task ReplyAsync(SocketInteraction interaction, string message)
    {
        if (interaction.HasResponded)
            await interaction.ModifyOriginalResponseAsync(properties => properties.Content = message);
        else
            await interaction.RespondAsync(message, ephemeral: true, allowedMentions: AllowedMentions.None);
    }
}

