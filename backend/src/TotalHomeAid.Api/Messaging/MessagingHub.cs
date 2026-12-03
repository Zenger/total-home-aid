using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.IdentityModel.JsonWebTokens;

namespace TotalHomeAid.Api.Messaging;

/// <summary>
/// Real-time push for chat: the server sends "messageCreated" and "conversationRead" events.
/// Messages are sent with the REST API, not through the hub.
/// Connect to /hubs/messaging with ?access_token=&lt;access token&gt;.
/// </summary>
[Authorize]
public sealed class MessagingHub : Hub
{
    public const string Path = "/hubs/messaging";
    public const string MessageCreated = "messageCreated";
    public const string ConversationRead = "conversationRead";
}

/// <summary>SignalR addresses users by the token's "sub" claim (the user id).</summary>
public sealed class SubjectUserIdProvider : IUserIdProvider
{
    public string? GetUserId(HubConnectionContext connection) =>
        connection.User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
}
