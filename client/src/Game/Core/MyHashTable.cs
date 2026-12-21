using System.Collections;

public class MyHashTable
{
	public Hashtable h = new Hashtable();
	private int peakCount;

	public object get(object k)
	{
		return h[k];
	}

	public void clear()
	{
		bool oversized = peakCount > 64 || h.Count > 64;
		h.Clear();
		if (oversized) h = new Hashtable();
		peakCount = 0;
	}

	public IDictionaryEnumerator GetEnumerator()
	{
		return h.GetEnumerator();
	}

	public int size()
	{
		return h.Count;
	}

	public void put(object k, object v)
	{
		if (h.ContainsKey(k))
		{
			h.Remove(k);
		}
		h.Add(k, v);
		if (h.Count > peakCount) peakCount = h.Count;
	}

	public void remove(object k)
	{
		h.Remove(k);
	}

	public void Remove(string key)
	{
		h.Remove(key);
	}

	public bool containsKey(object key)
	{
		return h.ContainsKey(key);
	}
}
