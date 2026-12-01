using System.Text;

// Versioned room envelope and bounded match channel. Never transmit seeds/account tokens.
public static class PvpRoomProtocol
{
    public const ushort Version = 6;
    public const string Channel = "card.room.v6";
    public const string MatchChannel = "card.duel.v6";
    public const int MaxPayloadBytes = 32768;
    public const byte Welcome = 1, Ready = 2, Ping = 3, Pong = 4;
    public const int PacketBytes = sizeof(byte) + sizeof(int);
    public const int MaxCodeLength = 12;
    private const string Handshake = "card-room/6";
    internal const string VersionMismatch =
        "Game versions differ. Both players must update to the same version before joining.";
    internal const string RoomFull = "This room already has two players.";

    internal static byte[] CreateConnectionData(string gameVersion, string catalogFingerprint) =>
        Encoding.UTF8.GetBytes(Handshake + "|" + gameVersion + "|" + catalogFingerprint);

    internal static string CheckJoin(byte[] payload, byte[] expected, bool roomAvailable)
    {
        if (!roomAvailable) return RoomFull;
        if (payload == null || expected == null || payload.Length != expected.Length)
            return VersionMismatch;
        for (int i = 0; i < expected.Length; i++)
            if (payload[i] != expected[i]) return VersionMismatch;
        return "";
    }

    internal static string JoinFailureMessage(string reason)
    {
        if (reason == VersionMismatch || reason == "Room-test versions differ.")
            return VersionMismatch;
        if (reason == RoomFull) return RoomFull;
        return "Could not join the room. Check the room code, your connection, and that both players use the same game version.";
    }

    public static bool TryCode(string input, out string code)
    {
        code = (input ?? "").Trim().ToUpperInvariant();
        if (code.Length < 6 || code.Length > MaxCodeLength) return false;
        foreach (char character in code)
            if (!(character >= 'A' && character <= 'Z') &&
                !(character >= '0' && character <= '9')) return false;
        return true;
    }
}
