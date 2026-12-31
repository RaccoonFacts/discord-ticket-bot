$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
$previousToken = $env:DISCORD_BOT_TOKEN

try {
    if (-not (Test-Path -LiteralPath 'bot-settings.json' -PathType Leaf)) {
        throw 'Copy bot-settings.example.json to bot-settings.json and fill in the three Discord IDs first.'
    }

    dotnet run --project DiscordTicketBot.csproj -- --check
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    if ([string]::IsNullOrWhiteSpace($previousToken)) {
        $secret = Read-Host 'Discord bot token' -AsSecureString
        try {
            $credential = [System.Net.NetworkCredential]::new('', $secret)
            $env:DISCORD_BOT_TOKEN = $credential.Password
        }
        finally {
            $secret.Dispose()
        }
    }

    dotnet run --project DiscordTicketBot.csproj --no-build
    exit $LASTEXITCODE
}
finally {
    $env:DISCORD_BOT_TOKEN = $previousToken
    Pop-Location
}
