namespace GameFormsService.Services;

/// <summary>Потокобезопасный LRU-кэш документов печати. Ключ — идентификатор комплекта.</summary>
public sealed class BoundedPrintCache<T> where T : class
{
    private readonly int capacity;
    private readonly object sync = new();
    private readonly Dictionary<int, LinkedListNode<(int Key, T Value)>> entries = new();
    private readonly LinkedList<(int Key, T Value)> order = new();

    public BoundedPrintCache(int capacity = 128)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        this.capacity = capacity;
    }

    public int Count
    {
        get { lock (sync) return entries.Count; }
    }

    public bool TryGet(int key, out T? value)
    {
        lock (sync)
        {
            if (!entries.TryGetValue(key, out var node))
            {
                value = null;
                return false;
            }
            order.Remove(node);
            order.AddFirst(node);
            value = node.Value.Value;
            return true;
        }
    }

    public void Set(int key, T value)
    {
        lock (sync)
        {
            if (entries.TryGetValue(key, out var existing))
            {
                order.Remove(existing);
                entries.Remove(key);
            }
            var node = new LinkedListNode<(int Key, T Value)>((key, value));
            order.AddFirst(node);
            entries[key] = node;
            while (entries.Count > capacity && order.Last is { } last)
            {
                order.RemoveLast();
                entries.Remove(last.Value.Key);
            }
        }
    }

    public void Invalidate(int key)
    {
        lock (sync)
        {
            if (!entries.Remove(key, out var node)) return;
            order.Remove(node);
        }
    }

    public void Clear()
    {
        lock (sync)
        {
            entries.Clear();
            order.Clear();
        }
    }
}
