using System;

public static class BoundedStringQueue
{
    public const int MaxMessageCharacters = 1024;

    public static void Enqueue(MyVector queue, string value, int capacity, int preservedLeadingItems = 0)
    {
        if (queue == null) throw new ArgumentNullException(nameof(queue));
        if (value == null || capacity <= 0) return;
        value = LimitLength(value);

        int preserve = preservedLeadingItems;
        if (preserve < 0) preserve = 0;
        if (preserve > queue.size()) preserve = queue.size();
        while (queue.size() >= capacity)
        {
            int removeAt = preserve < queue.size() ? preserve : queue.size() - 1;
            queue.removeElementAt(removeAt);
            if (preserve > queue.size()) preserve = queue.size();
        }
        queue.addElement(value);
    }

    public static string LimitLength(string value)
    {
        if (value == null || value.Length <= MaxMessageCharacters) return value;
        int length = MaxMessageCharacters - 3;
        if (char.IsHighSurrogate(value[length - 1])) length--;
        return value.Substring(0, length) + "...";
    }
}
