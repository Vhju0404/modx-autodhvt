using System;

internal struct BossAttackTargets
{
    private Char[] characters;
    private long[] damage;
    internal int Count => System.Math.Min(characters?.Length ?? 0, damage?.Length ?? 0);
    internal Char First
    {
        get { for (int i = 0; i < Count; i++) if (characters[i] != null) return characters[i]; return null; }
    }
    internal Char Character(int index) => characters[index];
    internal long Damage(int index) => damage[index];
    internal bool OwnsArrays => characters != null || damage != null;
    internal void Assign(Char[] targets, long[] values) { characters = targets; damage = values; }
    internal void Remove(Char departing)
    {
        if (characters == null) return;
        for (int i = 0; i < characters.Length; i++) if (ReferenceEquals(characters[i], departing)) characters[i] = null;
        if (First == null) Clear();
    }
    internal void Clear() { characters = null; damage = null; }
}
