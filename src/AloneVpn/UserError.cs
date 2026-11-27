namespace AloneVpn;

/// <summary>A failure the user can act on; printed without a stack trace.</summary>
internal sealed class UserError(string message) : Exception(message);
