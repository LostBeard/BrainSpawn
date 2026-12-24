using System.Buffers.Text;
using SpawnDev.Swarm.Canonical;
using SpawnDev.Swarm.Pairing;

namespace BrainSpawn.Hive;

/// <summary>An invitation as a link. A phone's camera reads it off the screen and opens the web app with it.</summary>
public static class Invitation
{
    /// <summary>What follows the # stays in the browser: no server gets to see the invitation.</summary>
    public const string Start = "https://brain.spawndev.com/#/join/";

    public static string Link(PairingInvite invite) => Start + Base64Url.EncodeToString(invite.ToBytes());

    /// <summary>Reads the link, or only its last part. Null when it is no invitation.</summary>
    public static PairingInvite? Read(string? text)
    {
        var code = text?.Trim() ?? "";
        code = code[(code.LastIndexOf('/') + 1)..];
        if (code.Length is 0 or > 1024) return null;
        try { return PairingInvite.FromBytes(Base64Url.DecodeFromChars(code)) is { TrackerUrl: { } hub } invite && Uri.TryCreate(hub, UriKind.Absolute, out var address) && address.Scheme is "wss" or "ws" ? invite : null; }
        catch (Exception ex) when (ex is CanonicalFormatException or FormatException or ArgumentException) { return null; }
    }
}
