namespace LagTech.Core;

/// <summary>固定長のリングバッファ。追加時にメモリを確保しない。</summary>
public sealed class RingBuffer<T>(int capacity)
{
    private readonly T[] _items = new T[capacity];
    private readonly Lock _gate = new();
    private int _next, _count;

    public int Count { get { lock (_gate) return _count; } }

    public void Add(in T item)
    {
        lock (_gate)
        {
            _items[_next] = item;
            _next = (_next + 1) % _items.Length;
            if (_count < _items.Length) _count++;
        }
    }

    /// <summary>新しい方から最大 max 件を、古い順で返す。</summary>
    public T[] Latest(int max = int.MaxValue)
    {
        lock (_gate)
        {
            int n = Math.Min(max, _count);
            var result = new T[n];
            int start = (_next - n + _items.Length) % _items.Length;
            for (int i = 0; i < n; i++) result[i] = _items[(start + i) % _items.Length];
            return result;
        }
    }

    /// <summary>末尾から条件を満たす要素だけを古い順で返す（時系列データの直近 N 分抽出用）。</summary>
    public List<T> LatestWhile(Func<T, bool> predicate)
    {
        lock (_gate)
        {
            int len = _items.Length, matched = 0;
            while (matched < _count)
            {
                int idx = (_next - 1 - matched + len) % len;
                if (!predicate(_items[idx])) break;
                matched++;
            }
            var result = new List<T>(matched);
            int start = (_next - matched + len) % len;
            for (int i = 0; i < matched; i++) result.Add(_items[(start + i) % len]);
            return result;
        }
    }
}
