using System.Globalization;

internal enum TicketStatus
{
    Open,
    Closing,
    Closed
}

internal sealed record TicketState(ulong OwnerId, ulong ClaimedBy, TicketStatus Status)
{
    private const string Prefix = "mod-support-v1";

    public string ToTopic() => FormattableString.Invariant(
        $"{Prefix}:{OwnerId}:{ClaimedBy}:{Status.ToString().ToLowerInvariant()}");

    public static TicketState? FromTopic(string? topic)
    {
        string[]? parts = topic?.Split(':');
        if (parts is not [Prefix, var owner, var claim, var state]
            || !ulong.TryParse(owner, NumberStyles.None, CultureInfo.InvariantCulture, out ulong ownerId)
            || ownerId == 0
            || !ulong.TryParse(claim, NumberStyles.None, CultureInfo.InvariantCulture, out ulong claimedBy))
        {
            return null;
        }

        return state switch
        {
            "open" => new(ownerId, claimedBy, TicketStatus.Open),
            "closing" => new(ownerId, claimedBy, TicketStatus.Closing),
            "closed" => new(ownerId, claimedBy, TicketStatus.Closed),
            _ => null
        };
    }
}
