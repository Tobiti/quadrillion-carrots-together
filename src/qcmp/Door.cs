using System.Security.Cryptography;
using System.Text;

namespace Qcmp;

/// <summary>
/// Host: who may come into the game. Strangers can reach a game that is hosted by IP address, so it can have a password;
/// on Steam only the lobby's members get this far. Whoever the host removed stays out until it stops hosting or lets them
/// back in. Whoever is in may always connect again: after a break, or when the host loads another world.
///
/// The password itself is never sent: the host sends each address a number of its own, and the answer is that number
/// signed with the password.
/// </summary>
internal sealed class Door(Func<ulong, ulong> person)
{
    public enum Answer { In, NeedsPassword, WrongPassword, Removed, Wait }

    private const int ChallengeBytes = 16;
    /// <summary>After a wrong password, nobody at that address gets another try for so long.</summary>
    private const int WrongMs = 2000;

    public string Password = "";
    private readonly byte[] _secret = RandomNumberGenerator.GetBytes(32);
    private readonly HashSet<ulong> _letIn = [], _removed = []; // connections; people
    private readonly Dictionary<ulong, long> _wrongUntil = [];   // people

    public int Removed => _removed.Count;

    /// <summary>The number that an address has to sign: always the same one, so nothing is kept for strangers.</summary>
    public byte[] Challenge(ulong ep) => HMACSHA256.HashData(_secret, BitConverter.GetBytes(ep))[..ChallengeBytes];

    public static byte[] Sign(string password, byte[] challenge) => HMACSHA256.HashData(Encoding.UTF8.GetBytes(password), challenge);

    public Answer Ask(ulong ep, byte[] signed, long now)
    {
        if (_letIn.Contains(ep)) return Answer.In;
        ulong who = person(ep);
        if (_removed.Contains(who)) return Answer.Removed;
        if (Password.Length > 0)
        {
            if (signed.Length == 0) return Answer.NeedsPassword;
            if (_wrongUntil.TryGetValue(who, out var until) && now < until) return Answer.Wait;
            if (!CryptographicOperations.FixedTimeEquals(signed, Sign(Password, Challenge(ep))))
            {
                if (_wrongUntil.Count >= 1024) _wrongUntil.Clear();
                _wrongUntil[who] = now + WrongMs;
                return Answer.WrongPassword;
            }
        }
        return Answer.In;
    }

    /// <summary>They are a player here now.</summary>
    public void LetIn(ulong ep)
    {
        if (_letIn.Count >= 1024) _letIn.Clear(); // they'd be asked again, no more
        _letIn.Add(ep);
    }

    public void Remove(ulong ep)
    {
        _letIn.Remove(ep);
        _removed.Add(person(ep));
    }

    public void LetAllBack() => _removed.Clear();
}
