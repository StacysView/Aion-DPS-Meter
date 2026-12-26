using System.Buffers.Binary;

namespace AionDPS.Aion2;

/// <summary>
/// The own Pantheon: which pieces the player owns and which are placed (17 places: 1-12 artworks, 13-16 statues, 17 the colossus). The login's <c>AF8A</c> frame lists every owned
/// piece (<c>n u8 | n x (id u32, place u8)</c>, place 0 = not placed), a few seconds BEFORE the frame that names the character; <c>B18A</c>, of the same shape, brings each change:
/// the pieces that moved, place 0 = taken off (Stacy's test of 2026-12-26, 25 changes; the login list after SkeeveAN, MIT). For the site's page "CP gains", which
/// says what to replace with what (<see cref="Upload.ForgeUpload.PantheonOf"/>). Kept in memory only.
/// </summary>
public sealed class Aion2Pantheon
{
    public const int LoginOpcode = 0xAF8A, ChangeOpcode = 0xB18A;
    public const int Places = 17;

    /// <summary>The owned pieces and the placed ones, by the game's own numbers, in rising order.</summary>
    public sealed record State(IReadOnlyList<int> Owned, IReadOnlyList<int> Placed);

    private readonly object _gate = new();
    private Dictionary<int, int>? _pieces;
    private bool _named;

    /// <summary>Null before a login was seen (a meter started in the middle of the game), and between a login list and the frame that says whose it is.</summary>
    public State? Now
    {
        get
        {
            lock (_gate)
            {
                return _pieces is null || !_named ? null
                    : new State(_pieces.Keys.Order().ToList(), _pieces.Where(p => p.Value > 0).Select(p => p.Key).Order().ToList());
            }
        }
    }

    public void Note(int opcode, ReadOnlySpan<byte> frame)
    {
        if (opcode is not (LoginOpcode or ChangeOpcode) || !TryRead(frame, out var list))
        {
            return;
        }

        lock (_gate)
        {
            if (opcode == LoginOpcode)
            {
                _pieces = list.ToDictionary(p => p.Id, p => p.Place);
                _named = false;
            }
            else if (_pieces is not null)
            {
                foreach (var (id, place) in list)
                {
                    if (place > 0 && _pieces.FirstOrDefault(p => p.Value == place) is { Key: > 0 } there)
                    {
                        _pieces[there.Key] = 0; // one piece per place, even if the game does not name the one that left
                    }

                    _pieces[id] = place;
                }
            }
        }
    }

    /// <summary>The own character's frame came: the list read at this login is theirs.</summary>
    public void NoteCharacter()
    {
        lock (_gate)
        {
            _named = _pieces is not null;
        }
    }

    /// <summary>Strict: the exact length, each piece once, known places. Nothing foreign is taken for it.</summary>
    internal static bool TryRead(ReadOnlySpan<byte> frame, out List<(int Id, int Place)> pieces)
    {
        pieces = [];
        if (frame.Length < 8 || frame.Length != 3 + 5 * frame[2])
        {
            return false;
        }

        var seen = new HashSet<int>();
        for (int at = 3; at < frame.Length; at += 5)
        {
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(frame[at..]);
            int place = frame[at + 4];
            if (id is 0 or > 100_000 || place > Places || !seen.Add((int)id))
            {
                return false;
            }

            pieces.Add(((int)id, place));
        }

        return true;
    }
}
