using System.Collections.Generic;

namespace ArcanumLib.Caching;

/// <summary>
/// Bounded, fixed-window suppression. Suppressed attempts never extend a window.
/// The owning logger or render thread serializes access, including sampling world time.
/// </summary>
internal sealed class CooldownCache<TKey>(IEqualityComparer<TKey>? comparer = null) where TKey : notnull
{
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, long At)>> entries = new(comparer);
    private readonly LinkedList<(TKey Key, long At)> order = new();

    internal bool IsSuppressed(TKey key, long now, int intervalMs, int capacity)
    {
        if (order.Last is { } newest && now < newest.Value.At) Clear();
        while (order.First is { } oldest &&
               (entries.Count > capacity || now - oldest.Value.At >= intervalMs))
            Remove(oldest.Value.Key);

        return entries.ContainsKey(key);
    }

    internal void Record(TKey key, long now, int capacity)
    {
        if (entries.Count == capacity) Remove(order.First!.Value.Key);
        entries.Add(key, order.AddLast((key, now)));
    }

    internal void Remove(TKey key)
    {
        if (entries.Remove(key, out var node)) order.Remove(node);
    }

    internal void Clear()
    {
        entries.Clear();
        order.Clear();
    }
}
