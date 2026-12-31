#!/usr/bin/env bash
set -euo pipefail

# Discord Ticket Bot — deploy to a fresh Ubuntu/Debian VPS
# Usage: ssh root@your-vps 'bash -s' < deploy.sh

BOT_DIR="/opt/ticketbot"
SERVICE_USER="ticketbot"

echo "=== Installing .NET 10 runtime ==="
apt-get update -qq
apt-get install -y -qq wget apt-transport-https
wget -q https://dot.net/v1/dotnet-install.sh -O /tmp/dotnet-install.sh
chmod +x /tmp/dotnet-install.sh
/tmp/dotnet-install.sh --channel 10.0 --runtime dotnet --install-dir /usr/share/dotnet
ln -sf /usr/share/dotnet/dotnet /usr/bin/dotnet

echo "=== Creating service user ==="
id "$SERVICE_USER" &>/dev/null || useradd -r -s /usr/sbin/nologin "$SERVICE_USER"

echo "=== Setting up bot directory ==="
mkdir -p "$BOT_DIR/data/transcripts"
chown -R "$SERVICE_USER:$SERVICE_USER" "$BOT_DIR"

echo "=== Publishing bot ==="
if [ -f "DiscordTicketBot.csproj" ]; then
    dotnet publish -c Release -r linux-x64 --self-contained -o "$BOT_DIR"
    chown -R "$SERVICE_USER:$SERVICE_USER" "$BOT_DIR"
else
    echo "Run this from the project directory, or copy the published files to $BOT_DIR"
fi

echo "=== Installing systemd service ==="
cp ticketbot.service /etc/systemd/system/ticketbot.service 2>/dev/null || cat > /etc/systemd/system/ticketbot.service << 'UNIT'
[Unit]
Description=Discord Ticket Bot
After=network-online.target
Wants=network-online.target

[Service]
Type=simple
User=ticketbot
WorkingDirectory=/opt/ticketbot
ExecStart=/opt/ticketbot/DiscordTicketBot
Restart=always
RestartSec=10
Environment=DISCORD_BOT_TOKEN=YOUR_TOKEN_HERE
Environment=DOTNET_ENVIRONMENT=Production

[Install]
WantedBy=multi-user.target
UNIT

echo ""
echo "=== Almost done! ==="
echo ""
echo "1. Set your bot token:"
echo "   sudo systemctl edit ticketbot"
echo "   Add:  [Service]"
echo "         Environment=DISCORD_BOT_TOKEN=your-token-here"
echo ""
echo "2. Copy bot-settings.json to $BOT_DIR/"
echo ""
echo "3. Start the bot:"
echo "   sudo systemctl daemon-reload"
echo "   sudo systemctl enable --now ticketbot"
echo ""
echo "4. Check status:"
echo "   sudo systemctl status ticketbot"
echo "   sudo journalctl -u ticketbot -f"
