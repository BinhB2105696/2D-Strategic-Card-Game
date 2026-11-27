using System;
using System.Security.Cryptography;
using System.Text;

public enum DuelOpeningChoice { None, Rock, Paper, Scissors }

public static class DuelOpening
{
    public static bool IsChoice(DuelOpeningChoice choice) =>
        choice >= DuelOpeningChoice.Rock && choice <= DuelOpeningChoice.Scissors;

    // Seat 0 or 1 wins. A tie has no starting player.
    public static int Winner(DuelOpeningChoice first, DuelOpeningChoice second)
    {
        if (!IsChoice(first) || !IsChoice(second))
            throw new ArgumentException("Both players must choose Rock, Paper, or Scissors.");
        return first == second ? -1 : ((int)first - (int)second + 3) % 3 == 1 ? 0 : 1;
    }

    public static string Commitment(string matchId, int round, int seat, DuelOpeningChoice choice, Guid nonce)
    {
        string value = FormattableString.Invariant($"{matchId}:{round}:{seat}:{(int)choice}:{nonce:N}");
        using (SHA256 hash = SHA256.Create())
            return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(value)));
    }
}
