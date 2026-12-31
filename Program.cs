using Discord;
using Discord.WebSocket;
using System.Text.Json;

if (args.Length > 1 || (args.Length == 1 && args[0] != "--check"))
{
    Console.Error.WriteLine("Usage: dotnet run -- [--check]");
    return 2;
}

bool checkOnly = args.Length == 1;
BotSettings settings;
try
{
    settings = BotSettings.Load(Path.Combine(Environment.CurrentDirectory, "bot-settings.json"));
}
catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
{
    Console.Error.WriteLine($"Configuration: {error.Message}");
    return 2;
}

if (checkOnly)
{
    Console.WriteLine($"Valid settings for guild {settings.GuildId}. Discord has not been contacted.");
    return 0;
}

string? token = Environment.GetEnvironmentVariable("DISCORD_BOT_TOKEN")?.Trim();
if (string.IsNullOrEmpty(token))
{
    Console.Error.WriteLine("Set DISCORD_BOT_TOKEN for this process or run .\\Start-Bot.ps1.");
    return 2;
}

using var shutdown = new CancellationTokenSource();
ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    shutdown.Cancel();
};
Console.CancelKeyPress += onCancel;

using var client = new DiscordSocketClient(new DiscordSocketConfig
{
    GatewayIntents = GatewayIntents.Guilds | GatewayIntents.MessageContent,
    LogLevel = LogSeverity.Info
});

var bot = new TicketBot(client, settings, Path.Combine(Environment.CurrentDirectory, "data", "transcripts"));
bot.Attach();

try
{
    await client.LoginAsync(TokenType.Bot, token);
    await client.StartAsync();
    var readiness = await Task.WhenAny(bot.Ready, Task.Delay(TimeSpan.FromSeconds(45), shutdown.Token));
    if (readiness != bot.Ready && !shutdown.IsCancellationRequested)
    {
        Console.Error.WriteLine("Discord did not become ready. Check the console log, token, and Message Content Intent.");
        return 1;
    }

    shutdown.Token.ThrowIfCancellationRequested();
    await bot.Ready;
    await Task.Delay(Timeout.InfiniteTimeSpan, shutdown.Token);
}
catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
{
    Console.WriteLine("Stopping ticket bot.");
}
catch (Exception error)
{
    Console.Error.WriteLine($"Startup failed: {error.Message}");
    return 1;
}
finally
{
    Console.CancelKeyPress -= onCancel;
    await client.StopAsync();
}

return 0;

internal sealed record BotSettings(ulong GuildId, ulong StaffRoleId, ulong TicketCategoryId)
{
    public static BotSettings Load(string path)
    {
        if (!File.Exists(path))
            throw new InvalidDataException("Copy bot-settings.example.json to bot-settings.json and fill in the three Discord IDs.");

        var settings = JsonSerializer.Deserialize<BotSettings>(File.ReadAllText(path));
        if (settings is null || settings.GuildId == 0 || settings.StaffRoleId == 0 || settings.TicketCategoryId == 0)
            throw new InvalidDataException("GuildId, StaffRoleId, and TicketCategoryId must be nonzero Discord IDs.");
        if (settings.StaffRoleId == settings.GuildId)
            throw new InvalidDataException("StaffRoleId must be a dedicated staff role, not @everyone.");

        return settings;
    }
}
