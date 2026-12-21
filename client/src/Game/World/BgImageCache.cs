using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

public sealed class BgImageCache
{
	private readonly ConcurrentDictionary<string, Image> images = new(StringComparer.Ordinal);

	public Image Get(string key) => images.TryGetValue(key, out Image image) ? image : null;

	public void Set(string key, Image image) => images[key] = image;

	public bool Remove(string key) => images.TryRemove(key, out _);

	public bool ContainsKey(string key) => images.ContainsKey(key);

	public void Clear() => images.Clear();
}
