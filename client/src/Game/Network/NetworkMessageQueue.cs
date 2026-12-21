using System;
using System.Collections.Generic;
using System.Threading;

#nullable disable

internal sealed class NetworkMessageQueue<T> where T : class
{
	internal const int MaxQueuedBytes = 1024 * 1024;
	internal const int MaxQueuedMessages = 256;
	private const int MinimumMessageCharge = 64;

	internal sealed class Entry
	{
		internal readonly T Item;
		internal readonly int Charge;
		internal Entry(T item, int charge) { Item = item; Charge = charge; }
	}

	internal sealed class GenerationState
	{
		internal readonly int Generation;
		internal readonly Queue<Entry> Items = new Queue<Entry>(32);
		internal long QueuedBytes;
		internal long ReservedBytes;
		internal int ReservedCount;
		internal bool Closed;
		internal GenerationState(int generation) { Generation = generation; }
	}

	private readonly object syncRoot = new object();
	private GenerationState state = new GenerationState(0);

	internal int Generation
	{
		get { lock (syncRoot) return state.Generation; }
	}
	internal (int Count, long ChargedBytes, int ReservedCount, long ReservedBytes) GetMemorySnapshot()
	{
		lock (syncRoot) return (state.Items.Count, state.QueuedBytes, state.ReservedCount, state.ReservedBytes);
	}

	internal int Reset(Action<T> release = null)
	{
		lock (syncRoot)
		{
			GenerationState old = state;
			old.Closed = true;
			if (release != null) foreach (Entry entry in old.Items) release(entry.Item);
			old.Items.Clear();
			old.QueuedBytes = 0;
			state = new GenerationState(old.Generation + 1);
			Monitor.PulseAll(syncRoot);
			return state.Generation;
		}
	}

	internal Reservation Reserve(int generation, int payloadBytes)
	{
		if (payloadBytes < 0) throw new ArgumentOutOfRangeException(nameof(payloadBytes));
		int charge = payloadBytes < MinimumMessageCharge ? MinimumMessageCharge : payloadBytes;
		lock (syncRoot)
		{
			GenerationState target = state;
			if (target.Closed || target.Generation != generation) return null;

			while (!target.Closed && ReferenceEquals(state, target) &&
				(target.Items.Count + target.ReservedCount > 0) &&
				(target.Items.Count + target.ReservedCount >= MaxQueuedMessages ||
				 target.QueuedBytes + target.ReservedBytes + charge > MaxQueuedBytes))
			{
				Monitor.Wait(syncRoot);
			}

			if (target.Closed || !ReferenceEquals(state, target)) return null;
			target.ReservedBytes += charge;
			target.ReservedCount++;
			return new Reservation(this, target, charge);
		}
	}

	internal bool Enqueue(T item, int generation, int payloadBytes)
	{
		Reservation reservation = Reserve(generation, payloadBytes);
		if (reservation == null) return false;
		using (reservation) return reservation.Commit(item);
	}

	internal bool TryPeek(out T item)
	{
		lock (syncRoot)
		{
			if (state.Items.Count == 0)
			{
				item = null;
				return false;
			}

			item = state.Items.Peek().Item;
			return true;
		}
	}
	internal void RemoveWhere(Predicate<T> predicate, Action<T> release)
	{
		lock (syncRoot)
		{
			int count = state.Items.Count;
			for (int i = 0; i < count; i++)
			{
				Entry entry = state.Items.Dequeue();
				if (predicate(entry.Item)) { state.QueuedBytes -= entry.Charge; release(entry.Item); }
				else state.Items.Enqueue(entry);
			}
			Monitor.PulseAll(syncRoot);
		}
	}

	internal bool RemoveHead(T expectedItem)
	{
		lock (syncRoot)
		{
			if (state.Items.Count == 0 || !ReferenceEquals(state.Items.Peek().Item, expectedItem))
				return false;

			Entry entry = state.Items.Dequeue();
			state.QueuedBytes -= entry.Charge;
			Monitor.PulseAll(syncRoot);
			return true;
		}
	}

	private bool Commit(GenerationState target, int charge, T item)
	{
		lock (syncRoot)
		{
			target.ReservedBytes -= charge;
			target.ReservedCount--;
			if (target.Closed || !ReferenceEquals(state, target))
			{
				Monitor.PulseAll(syncRoot);
				return false;
			}

			target.Items.Enqueue(new Entry(item, charge));
			target.QueuedBytes += charge;
			return true;
		}
	}

	private void Cancel(GenerationState target, int charge)
	{
		lock (syncRoot)
		{
			target.ReservedBytes -= charge;
			target.ReservedCount--;
			Monitor.PulseAll(syncRoot);
		}
	}

	internal sealed class Reservation : IDisposable
	{
		private NetworkMessageQueue<T> owner;
		private readonly GenerationState generation;
		private readonly int charge;
		private int completed;

		internal Reservation(NetworkMessageQueue<T> owner, GenerationState generation, int charge)
		{
			this.owner = owner;
			this.generation = generation;
			this.charge = charge;
		}

		internal bool Commit(T item)
		{
			if (Interlocked.Exchange(ref completed, 1) != 0) return false;
			NetworkMessageQueue<T> queue = Interlocked.Exchange(ref owner, null);
			return queue != null && queue.Commit(generation, charge, item);
		}

		public void Dispose()
		{
			if (Interlocked.Exchange(ref completed, 1) != 0) return;
			NetworkMessageQueue<T> queue = Interlocked.Exchange(ref owner, null);
			queue?.Cancel(generation, charge);
		}
	}
}
