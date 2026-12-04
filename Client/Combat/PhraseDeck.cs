namespace AionDPS.Combat;

/// <summary>
/// Phrases drawn like cards from a shuffled deck: none comes back before every other one was used,
/// and a new deck never starts with the phrase that ended the last one.
/// </summary>
public sealed class PhraseDeck
{
    private readonly int _count;
    private readonly Random _random;
    private readonly Queue<int> _left = new();
    private int _last = -1;

    public PhraseDeck(int count, Random? random = null)
    {
        _count = count;
        _random = random ?? new Random();
    }

    /// <summary>The index of the next phrase, 0 to count - 1.</summary>
    public int Draw()
    {
        if (_left.Count == 0)
        {
            int[] order = Enumerable.Range(0, _count).ToArray();
            _random.Shuffle(order);
            if (_count > 1 && order[0] == _last)
            {
                (order[0], order[^1]) = (order[^1], order[0]);
            }

            foreach (int index in order)
            {
                _left.Enqueue(index);
            }
        }

        _last = _left.Dequeue();
        return _last;
    }
}
