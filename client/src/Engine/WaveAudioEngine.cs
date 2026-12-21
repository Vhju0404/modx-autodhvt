using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

public sealed class WaveAudioEngine : IDisposable
{
    private const int OutputRate = 44100;
    private const int OutputChannels = 2;
    private const int BufferFrames = 256;
    private const int BufferSizeBytes = BufferFrames * OutputChannels * sizeof(short);
    private const int RingBufferCount = 4;
    private const int MaximumVoices = 12;
    private const int CacheBudgetBytes = 2 * 1024 * 1024;

    private sealed class Clip
    {
        public short[] Samples;
        public StreamingWav Stream;
        public long SampleBytes => (Samples?.LongLength ?? 0) * sizeof(short);
        public int Frames => Stream?.Frames ?? Samples.Length / Channels;
        public int Channels;
        public long LastUsed;
        public long LastTouched;
    }

    private struct Voice
    {
        public int Id;
        public Clip Clip;
        public StreamingWav.Cursor Cursor;
        public int Frame;
        public int Gain;
        public bool Loop;
    }

    private struct PendingPlay
    {
        public int Id;
        public float Volume;
        public bool Loop;
        public bool Music;
        public long RequestedAt;
    }
    private readonly record struct LoadRequest(int Id, int Generation);

    internal readonly struct LoadToken
    {
        private readonly WaveAudioEngine owner;
        private readonly int generation;
        internal LoadToken(WaveAudioEngine owner, int generation) { this.owner = owner; this.generation = generation; }
        internal void Check()
        {
            if (owner != null && System.Threading.Volatile.Read(ref owner.loadGeneration) != generation)
                throw new OperationCanceledException("Audio load ownership ended.");
        }
    }

    public static WaveAudioEngine Current { get; private set; }

    private readonly object gate = new object();
    private readonly string assetRoot;
    private readonly Dictionary<int, Clip> cache = new Dictionary<int, Clip>();
    private readonly HashSet<int> missing = new HashSet<int>();
    private readonly List<Voice> voices = new List<Voice>(MaximumVoices);
    private readonly Dictionary<int, int> loading = new();
    private readonly Queue<LoadRequest> loadQueue = new();
    private readonly List<int> expiredClips = new();
    private PendingPlay[] pendingPlays;
    private int[] accumulator;
    private short[] output;
    private long cachedBytes;
    private IntPtr device = IntPtr.Zero;
    private readonly IntPtr[] ringPointers = new IntPtr[RingBufferCount];
    private readonly WAVEHDR[] ringHeaders = new WAVEHDR[RingBufferCount];
    private long useCounter;
    private int masterVolume = 100;
    private int pendingPlayCount;
    private bool disposed;
    private System.Threading.Tasks.Task warmTask;
    private System.Threading.Tasks.Task loadTask;
    private int loadGeneration;
    private bool audioSubsystem;
    private PendingPlay[] suspendedMusic;
    internal static long WavReads;
	internal bool LoaderIdle { get { lock (gate) return loadTask == null; } }

    public WaveAudioEngine(string assetRoot = null)
    {
        this.assetRoot = assetRoot ?? Path.Combine(AppContext.BaseDirectory, "assets");
        for (int i = 0; i < RingBufferCount; i++)
        {
            ringPointers[i] = Marshal.AllocHGlobal(BufferSizeBytes);
            ringHeaders[i] = new WAVEHDR
            {
                lpData = ringPointers[i],
                dwBufferLength = (uint)BufferSizeBytes
            };
        }
    }

    public uint QueuedAudioBytes
    {
        get
        {
            lock (gate) return device == IntPtr.Zero ? 0 : GetQueuedBytesLocked();
        }
    }

    private uint GetQueuedBytesLocked()
    {
        if (device == IntPtr.Zero) return 0;
        uint total = 0;
        for (int i = 0; i < RingBufferCount; i++)
        {
            if ((ringHeaders[i].dwFlags & WHDR_PREPARED) != 0 && (ringHeaders[i].dwFlags & WHDR_DONE) == 0)
                total += ringHeaders[i].dwBufferLength;
        }
        return total;
    }

    internal long CachedSampleBytes
    {
        get
        {
            lock (gate)
            {
                long bytes = cachedBytes;
                foreach (Voice voice in voices) if (voice.Cursor != null) bytes += StreamingWav.Cursor.BufferBytes;
                return bytes;
            }
        }
    }

    internal (long Pcm, long Streams, long Mixer, uint Queued, int Voices) GetMemorySnapshot()
    {
        lock (gate)
        {
            long buffers = 0;
            foreach (Voice voice in voices) if (voice.Cursor != null) buffers += StreamingWav.Cursor.BufferBytes;
            return (cachedBytes, buffers, (accumulator?.LongLength ?? 0) * sizeof(int) + (output?.LongLength ?? 0) * sizeof(short),
                device == IntPtr.Zero ? 0 : GetQueuedBytesLocked(), voices.Count);
        }
    }
    internal (uint Device, bool Subsystem, int Pending, int PendingCapacity, int QueuedLoads, int CacheEntries) GetControlSnapshot()
    {
        lock (gate) return ((uint)(device == IntPtr.Zero ? 0 : 1), audioSubsystem, pendingPlayCount, pendingPlays?.Length ?? 0, loadQueue.Count, cache.Count);
    }

    public bool Initialize(int volume, bool openDevice = true)
    {
        lock (gate) return InitializeLocked(volume, openDevice);
    }

    private bool InitializeLocked(int volume, bool openDevice)
    {
        if (disposed) return false;
        masterVolume = System.Math.Clamp(volume, 0, 100);
        Current = this;
        if (masterVolume == 0) { StopAll(); CloseDevice(); TrimStoppedMetadata(); return true; }
        if (!openDevice || !PresentationState.Active || device != IntPtr.Zero) return true;

        if (!OperatingSystem.IsWindows()) return false;

        var format = new WAVEFORMATEX
        {
            wFormatTag = 1,
            nChannels = OutputChannels,
            nSamplesPerSec = OutputRate,
            nAvgBytesPerSec = OutputRate * OutputChannels * sizeof(short),
            nBlockAlign = OutputChannels * sizeof(short),
            wBitsPerSample = 16,
            cbSize = 0
        };

        int mmResult = waveOutOpen(out IntPtr hWaveOut, WAVE_MAPPER, ref format, IntPtr.Zero, IntPtr.Zero, 0);
        if (mmResult != 0 || hWaveOut == IntPtr.Zero)
        {
            audioSubsystem = false;
            device = IntPtr.Zero;
            return false;
        }

        device = hWaveOut;
        audioSubsystem = true;
        masterVolume = System.Math.Clamp(volume, 0, 100);
        Current = this;
        return true;
    }

    public void SetMasterVolume(int volume)
    {
        lock (gate)
        {
            masterVolume = System.Math.Clamp(volume, 0, 100);
            if (masterVolume == 0)
            {
                StopAll();
                CloseDevice();
                TrimStoppedMetadata();
            }
        }
    }

    public void Play(int id, float volume, bool loop, bool music)
    {
        if (!PresentationState.Active) return;
        if (volume <= 0f) return;
        lock (gate)
        {
            if (!PresentationState.Active || disposed || masterVolume == 0) return;
            if (device == IntPtr.Zero && !Initialize(masterVolume)) return;
            Clip clip = GetClip(id);
            if (clip == null)
            {
                if (missing.Contains(id)) return;
                if (!music)
                {
                    try
                    {
                        clip = LoadClip(id, PresentationState.Generation, default);
                        if (clip != null)
                        {
                            clip.LastUsed = ++useCounter;
                            clip.LastTouched = Environment.TickCount64;
                            cache[id] = clip;
                            cachedBytes += clip.SampleBytes;
                        }
                    }
                    catch { }
                }
                if (clip == null)
                {
                    QueuePendingPlay(id, volume, loop, music);
                    QueueLoad(id);
                    return;
                }
            }
            StartVoice(id, clip, volume, loop, music);
            UpdateLocked();
        }
    }

    public System.Threading.Tasks.Task WarmCommonEffects()
    {
        lock (gate)
        {
            if (!PresentationState.Active || disposed || device == IntPtr.Zero || masterVolume == 0) return System.Threading.Tasks.Task.CompletedTask;
            if (warmTask != null) return warmTask;

            ReadOnlySpan<int> commonIds = [4, 5, 6, 9, 10, 11, 14, 16];
            foreach (int id in commonIds)
                if (!cache.ContainsKey(id) && !missing.Contains(id)) QueueLoad(id);
            warmTask = loadTask ?? System.Threading.Tasks.Task.CompletedTask;
            return warmTask;
        }
    }

    private void QueueLoad(int id)
    {
        if (loading.TryGetValue(id, out int current) && current == loadGeneration) return;
        loading[id] = loadGeneration;
        if (loadQueue.Count >= 32)
        {
            LoadRequest oldest = loadQueue.Dequeue();
            if (loading.TryGetValue(oldest.Id, out int generation) && generation == oldest.Generation) loading.Remove(oldest.Id);
            RemovePendingPlays(oldest.Id);
        }
        loadQueue.Enqueue(new LoadRequest(id, loadGeneration));
        loadTask ??= System.Threading.Tasks.Task.Run(LoadQueuedClips);
    }

    private void LoadQueuedClips()
    {
        while (true)
        {
            LoadRequest request;
            lock (gate)
            {
                if (!PresentationState.Active || disposed || masterVolume == 0 || loadQueue.Count == 0)
                {
                    loadTask = null;
                    return;
                }
                request = loadQueue.Dequeue();
            }
            Clip clip = null;
            Exception failure = null;
            int presentationGeneration = PresentationState.Generation;
            try { clip = LoadClip(request.Id, presentationGeneration, new LoadToken(this, request.Generation)); }
            catch (Exception ex) { failure = ex; }
            PublishLoadedClip(request.Id, request.Generation, clip, failure);
        }
    }

    private void PublishLoadedClip(int id, int generation, Clip clip, Exception failure)
    {
        lock (gate)
        {
            if (loading.TryGetValue(id, out int current) && current == generation) loading.Remove(id);
            if (disposed || generation != loadGeneration) return;
            if (masterVolume == 0) { RemovePendingPlays(id); return; }
            if (clip == null)
            {
                missing.Add(id);
                if (failure != null)
                    Console.Error.WriteLine("Audio clip unavailable " + id + ": " + failure.Message);
                RemovePendingPlays(id);
                return;
            }
            if (!cache.TryGetValue(id, out Clip cached))
            {
                clip.LastUsed = ++useCounter;
                clip.LastTouched = Environment.TickCount64;
                cache.Add(id, clip);
                cachedBytes += clip.SampleBytes;
                cached = clip;
            }
            PlayPendingForClip(id, cached);
            EvictInactiveClips();
        }
    }

    private void QueuePendingPlay(int id, float volume, bool loop, bool music)
    {
        pendingPlays ??= new PendingPlay[MaximumVoices];
        if (music)
        {
            for (int i = pendingPlayCount - 1; i >= 0; i--)
            {
                if (pendingPlays[i].Id == id)
                {
                    pendingPlays[i] = new PendingPlay { Id = id, Volume = volume,
                        Loop = loop, Music = music, RequestedAt = Environment.TickCount64 };
                    return;
                }
            }
        }
        if (pendingPlayCount == pendingPlays.Length)
        {
            Array.Copy(pendingPlays, 1, pendingPlays, 0, pendingPlayCount - 1);
            pendingPlayCount--;
        }
        pendingPlays[pendingPlayCount++] = new PendingPlay { Id = id, Volume = volume,
            Loop = loop, Music = music, RequestedAt = Environment.TickCount64 };
    }

    private void PlayPendingForClip(int id, Clip clip)
    {
        long now = Environment.TickCount64;
        for (int i = 0; i < pendingPlayCount;)
        {
            PendingPlay request = pendingPlays[i];
            if (request.Id != id) { i++; continue; }
            RemovePendingAt(i);
            if ((request.Loop || now - request.RequestedAt <= 250) && masterVolume > 0)
                StartVoice(id, clip, request.Volume, request.Loop, request.Music);
        }
    }

    private void RemovePendingPlays(int id)
    {
        for (int i = 0; i < pendingPlayCount;)
        {
            if (pendingPlays[i].Id == id) RemovePendingAt(i);
            else i++;
        }
    }

    private void RemovePendingAt(int index)
    {
        pendingPlayCount--;
        if (index < pendingPlayCount)
            Array.Copy(pendingPlays, index + 1, pendingPlays, index, pendingPlayCount - index);
        pendingPlays[pendingPlayCount] = default;
    }

    private void StartVoice(int id, Clip clip, float volume, bool loop, bool music)
    {
        if (music)
        {
            for (int i = voices.Count - 1; i >= 0; i--)
            {
                Voice existing = voices[i];
                if (existing.Id < 3)
                {
                    if (existing.Id == id && existing.Loop == loop) return;
                    RemoveVoiceAt(i);
                }
            }
        }
        if (voices.Count >= MaximumVoices)
        {
            int oldestEffect = FindOldestEffectVoice();
            if (oldestEffect < 0) return;
            RemoveVoiceAt(oldestEffect);
        }
        StreamingWav.Cursor cursor = null;
        try { if (clip.Stream != null) cursor = new StreamingWav.Cursor(clip.Stream); }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }
        voices.Add(new Voice { Id = id, Clip = clip, Cursor = cursor, Frame = 0, Loop = loop,
            Gain = System.Math.Clamp((int)(volume * 32768f), 0, 32768) });
        accumulator ??= new int[BufferFrames * OutputChannels];
        output ??= new short[BufferFrames * OutputChannels];
    }

    public bool IsPlaying(int id)
    {
        lock (gate)
        {
            for (int i = 0; i < voices.Count; i++)
                if (voices[i].Id == id) return true;
            return false;
        }
    }

    public void Stop(int id)
    {
        lock (gate)
        {
            if (suspendedMusic != null && (uint)id < 3) suspendedMusic[id] = default;
            RemovePendingPlays(id);
            for (int i = voices.Count - 1; i >= 0; i--)
                if (voices[i].Id == id) RemoveVoiceAt(i);
            EvictInactiveClips();
        }
    }

    public void StopAll()
    {
        lock (gate)
        {
            pendingPlayCount = 0;
            pendingPlays = null;
            foreach (Voice voice in voices) voice.Cursor?.Dispose();
            voices.Clear();
            System.Threading.Interlocked.Increment(ref loadGeneration);
            loadQueue.Clear(); loading.Clear(); cache.Clear();
            cachedBytes = 0; accumulator = null; output = null;
            warmTask = null;
            suspendedMusic = null;
            ClearDeviceQueues();
            EvictInactiveClips();
        }
    }

    private void ClearDeviceQueues()
    {
        if (device != IntPtr.Zero)
        {
            waveOutReset(device);
            for (int i = 0; i < RingBufferCount; i++)
            {
                if ((ringHeaders[i].dwFlags & WHDR_PREPARED) != 0)
                {
                    waveOutUnprepareHeader(device, ref ringHeaders[i], (uint)Marshal.SizeOf<WAVEHDR>());
                }
                ringHeaders[i].dwFlags = 0;
            }
        }
    }

    public unsafe void Update()
    {
		if (!PresentationState.Active) return;
        if (device == IntPtr.Zero) return;
        lock (gate)
        {
            UpdateLocked();
        }
    }

    private unsafe void UpdateLocked()
    {
        if (device == IntPtr.Zero || voices.Count == 0 || masterVolume == 0)
        {
            return;
        }

            for (int b = 0; b < RingBufferCount; b++)
            {
                if ((ringHeaders[b].dwFlags & WHDR_DONE) != 0)
                {
                    waveOutUnprepareHeader(device, ref ringHeaders[b], (uint)Marshal.SizeOf<WAVEHDR>());
                    ringHeaders[b].dwFlags = 0;
                }
            }

            while (GetQueuedBytesLocked() < BufferFrames * OutputChannels * 2 * 2)
            {
                int freeSlot = -1;
                for (int b = 0; b < RingBufferCount; b++)
                {
                    if ((ringHeaders[b].dwFlags & WHDR_PREPARED) == 0)
                    {
                        freeSlot = b;
                        break;
                    }
                }
                if (freeSlot < 0) break;

                Array.Clear(accumulator);
                bool hadVoice = false;
                for (int i = voices.Count - 1; i >= 0; i--)
                {
                    Voice voice = voices[i];
                    short[] source = voice.Clip.Samples;
                    int channels = voice.Clip.Channels;
                    int frames = voice.Clip.Frames;
                    if (frames == 0) { RemoveVoiceAt(i); continue; }
                    hadVoice = true;
                    int gain = voice.Gain * masterVolume / 100;
                    bool failed = false;
                    for (int frame = 0; frame < BufferFrames; frame++)
                    {
                        if (voice.Frame >= frames)
                        {
                            if (!voice.Loop) break;
                            voice.Frame = 0;
                        }
                        int dst = frame * OutputChannels;
                        int src = voice.Frame * channels;
                        short sampleLeft, sampleRight;
                        if (voice.Cursor != null)
                        {
                            try { voice.Cursor.ReadFrame(voice.Frame, out sampleLeft, out sampleRight); }
                            catch (IOException) { failed = true; break; }
                            catch (UnauthorizedAccessException) { failed = true; break; }
                        }
                        else { sampleLeft = source[src]; sampleRight = channels == 1 ? sampleLeft : source[src + 1]; }
                        int left = sampleLeft * gain / 32768;
                        accumulator[dst] += left;
                        accumulator[dst + 1] += sampleRight * gain / 32768;
                        voice.Frame++;
                    }
                    if (failed || !voice.Loop && voice.Frame >= frames)
                        RemoveVoiceAt(i);
                    else
                        voices[i] = voice;
                }
                if (!hadVoice) break;
                for (int i = 0; i < output.Length; i++)
                    output[i] = (short)System.Math.Clamp(accumulator[i], short.MinValue, short.MaxValue);

                fixed (short* src = output)
                {
                    Buffer.MemoryCopy(src, (void*)ringPointers[freeSlot], BufferSizeBytes, BufferSizeBytes);
                }
                ringHeaders[freeSlot].dwBufferLength = (uint)BufferSizeBytes;
                ringHeaders[freeSlot].dwFlags = 0;
                waveOutPrepareHeader(device, ref ringHeaders[freeSlot], (uint)Marshal.SizeOf<WAVEHDR>());
                waveOutWrite(device, ref ringHeaders[freeSlot], (uint)Marshal.SizeOf<WAVEHDR>());

                if (voices.Count == 0) break;
            }
            EvictInactiveClips();
    }

    private int FindOldestEffectVoice()
    {
        for (int i = 0; i < voices.Count; i++)
            if (voices[i].Id >= 3) return i;
        return -1;
    }

    private void RemoveVoiceAt(int index)
    {
        voices[index].Cursor?.Dispose();
        voices.RemoveAt(index);
    }

    private bool IsClipActive(Clip clip)
    {
        foreach (Voice voice in voices) if (ReferenceEquals(voice.Clip, clip)) return true;
        for (int i = 0; i < pendingPlayCount; i++)
            if (cache.TryGetValue(pendingPlays[i].Id, out Clip pending) && ReferenceEquals(pending, clip)) return true;
        return false;
    }

    private Clip GetClip(int id)
    {
        if (cache.TryGetValue(id, out Clip cached))
        {
            cached.LastUsed = ++useCounter;
            cached.LastTouched = Environment.TickCount64;
            return cached;
        }
        return null;
    }

    private Clip LoadClip(int id, int presentationGeneration, LoadToken loadToken)
    {
        loadToken.Check(); PresentationState.CheckGeneration(presentationGeneration);
        string kind = id < 3 ? "music" : "sound";
        int number = id < 3 ? id : id - 3;
        string path = Path.Combine(assetRoot, "files", "res",
            kind, number + ".wav");
        if (!File.Exists(path)) return null;
        var descriptor = new StreamingWav(path, presentationGeneration, loadToken);
        if ((long)descriptor.Frames * descriptor.DecodedChannels * sizeof(short) > 64 * 1024)
            return new Clip { Stream = descriptor, Channels = descriptor.DecodedChannels };
        short[] samples = ReadWav(path, out int channels, presentationGeneration, loadToken);
        return new Clip { Samples = samples, Channels = channels };
    }

    internal void TrimUnused(long now)
    {
        lock (gate)
        {
            expiredClips.Clear();
            foreach (var pair in cache)
                if (now - pair.Value.LastTouched > 30000 && !IsClipActive(pair.Value)) expiredClips.Add(pair.Key);
            foreach (int id in expiredClips)
            {
                cachedBytes -= cache[id].SampleBytes; cache.Remove(id);
            }
            expiredClips.Clear();
            if (cache.Count == 0 && cache.EnsureCapacity(0) > 16) cache.TrimExcess();
            if (cache.Count == 0 && voices.Count == 0) { accumulator = null; output = null; }
        }
    }

    private void EvictInactiveClips()
    {
        while (cachedBytes > CacheBudgetBytes)
        {
            int oldestId = -1;
            long oldestUse = long.MaxValue;
            foreach (KeyValuePair<int, Clip> entry in cache)
            {
                if (entry.Value.LastUsed >= oldestUse || IsClipActive(entry.Value)) continue;
                oldestId = entry.Key;
                oldestUse = entry.Value.LastUsed;
            }
            if (oldestId < 0) break;
            cachedBytes -= cache[oldestId].SampleBytes;
            cache.Remove(oldestId);
        }
    }

    internal static short[] ReadWav(string path, out int decodedChannels, int presentationGeneration = -1, LoadToken loadToken = default)
    {
        loadToken.Check();
        PresentationState.CheckGeneration(presentationGeneration);
        System.Threading.Interlocked.Increment(ref WavReads);
        using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.Read, 16 * 1024, FileOptions.SequentialScan);
        if (stream.Length < 44) throw new InvalidDataException(path);

        Span<byte> header = stackalloc byte[12];
        stream.ReadExactly(header);
        if (!header.Slice(0, 4).SequenceEqual("RIFF"u8) ||
            !header.Slice(8, 4).SequenceEqual("WAVE"u8)) throw new InvalidDataException(path);

        int rate = 0, channels = 0, bits = 0, dataStart = 0, dataLength = 0;
        Span<byte> chunkHeader = stackalloc byte[8];
        Span<byte> format = stackalloc byte[16];
        while (stream.Position + chunkHeader.Length <= stream.Length)
        {
            loadToken.Check();
            stream.ReadExactly(chunkHeader);
            int length = BinaryPrimitives.ReadInt32LittleEndian(chunkHeader.Slice(4, 4));
            long start = stream.Position;
            if (length < 0 || start + length > stream.Length) throw new InvalidDataException(path);
            if (chunkHeader.Slice(0, 4).SequenceEqual("fmt "u8) && length >= 16)
            {
                stream.ReadExactly(format);
                if (BinaryPrimitives.ReadUInt16LittleEndian(format) != 1)
                    throw new InvalidDataException("Audio must be PCM WAV: " + path);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(format.Slice(2, 2));
                rate = BinaryPrimitives.ReadInt32LittleEndian(format.Slice(4, 4));
                bits = BinaryPrimitives.ReadUInt16LittleEndian(format.Slice(14, 2));
            }
            else if (chunkHeader.Slice(0, 4).SequenceEqual("data"u8))
            {
                dataStart = checked((int)start);
                dataLength = length;
                break;
            }
            long nextChunk = start + length + (length & 1);
            if (nextChunk > stream.Length) throw new InvalidDataException(path);
            stream.Position = nextChunk;
        }
        if (rate <= 0 || (channels != 1 && channels != 2) || bits != 16 || dataLength == 0 || dataLength % (channels * 2) != 0)
            throw new InvalidDataException("Unsupported audio format: " + path);
        int sourceFrames = dataLength / (channels * 2);
        int outputFrames = (int)((long)sourceFrames * OutputRate / rate);
        PresentationState.CheckGeneration(presentationGeneration);
        loadToken.Check();
        decodedChannels = channels == 2 && IdenticalStereo(stream, dataStart, dataLength, presentationGeneration, loadToken) ? 1 : channels;
        PresentationState.CheckGeneration(presentationGeneration);
        loadToken.Check();
        short[] result = new short[checked(outputFrames * decodedChannels)];
        if (rate == OutputRate)
        {
            stream.Position = dataStart;
            if (decodedChannels == channels)
            {
                Span<byte> destination = MemoryMarshal.AsBytes(result.AsSpan());
                for (int offset = 0; offset < destination.Length; offset += 4096)
                {
                    PresentationState.CheckGeneration(presentationGeneration);
                    loadToken.Check();
                    stream.ReadExactly(destination.Slice(offset, System.Math.Min(4096, destination.Length - offset)));
                }
            }
            else
            {
                Span<byte> block = stackalloc byte[4096];
                int position = 0;
                while (position < result.Length)
                {
                    PresentationState.CheckGeneration(presentationGeneration);
                    loadToken.Check();
                    int count = System.Math.Min(block.Length / 4, result.Length - position);
                    stream.ReadExactly(block[..(count * 4)]);
                    for (int i = 0; i < count; i++) result[position++] = BinaryPrimitives.ReadInt16LittleEndian(block.Slice(i * 4, 2));
                }
            }
            return result;
        }

        stream.Position = dataStart;
        Span<byte> sourceFrame = stackalloc byte[4];
        short previousLeft = 0, previousRight = 0, currentLeft = 0, currentRight = 0;
        int previousIndex = -1;
        int loadedFrame = -1;
        for (int frame = 0; frame < outputFrames; frame++)
        {
            if ((frame & 511) == 0) { PresentationState.CheckGeneration(presentationGeneration); loadToken.Check(); }
            double position = (double)frame * rate / OutputRate;
            int before = System.Math.Min((int)position, sourceFrames - 1);
            int after = System.Math.Min(before + 1, sourceFrames - 1);
            double fraction = position - before;
            while (loadedFrame < after)
            {
                stream.ReadExactly(sourceFrame.Slice(0, channels * 2));
                previousLeft = currentLeft;
                previousRight = currentRight;
                previousIndex = loadedFrame;
                loadedFrame++;
                currentLeft = BinaryPrimitives.ReadInt16LittleEndian(sourceFrame);
                currentRight = channels == 1
                    ? currentLeft
                    : BinaryPrimitives.ReadInt16LittleEndian(sourceFrame.Slice(2, 2));
            }
            short beforeLeft = before == loadedFrame ? currentLeft : previousLeft;
            short beforeRight = before == loadedFrame ? currentRight : previousRight;
            short afterLeft = currentLeft;
            short afterRight = currentRight;
            if (before != loadedFrame && before != previousIndex)
                throw new InvalidDataException("Invalid WAV frame sequence: " + path);
            for (int channel = 0; channel < decodedChannels; channel++)
            {
                int a = channel == 0 ? beforeLeft : beforeRight;
                int b = channel == 0 ? afterLeft : afterRight;
                result[frame * decodedChannels + channel] = (short)(a + (b - a) * fraction);
            }
        }
        return result;
    }

    private static bool IdenticalStereo(Stream stream, int offset, int length, int presentationGeneration, LoadToken loadToken)
    {
        stream.Position = offset;
        Span<byte> block = stackalloc byte[4096];
        while (length > 0)
        {
            PresentationState.CheckGeneration(presentationGeneration);
            loadToken.Check();
            int count = System.Math.Min(block.Length, length);
            stream.ReadExactly(block[..count]); length -= count;
            for (int i = 0; i < count; i += 4)
                if (block[i] != block[i + 2] || block[i + 1] != block[i + 3]) return false;
        }
        return true;
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            System.Threading.Interlocked.Increment(ref loadGeneration);
            suspendedMusic = null;
            warmTask = null;
            pendingPlayCount = 0;
            pendingPlays = null;
            foreach (Voice voice in voices) voice.Cursor?.Dispose();
            voices.Clear();
            CloseDevice();
            for (int i = 0; i < RingBufferCount; i++)
            {
                if (ringPointers[i] != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(ringPointers[i]);
                    ringPointers[i] = IntPtr.Zero;
                }
            }
            if (Current == this) Current = null;
            cache.Clear();
            cachedBytes = 0; accumulator = null; output = null;
            missing.Clear();
            loading.Clear();
            loadQueue.Clear(); expiredClips.Clear();
            TrimStoppedMetadata();
        }
    }

    internal void SuspendPresentation()
    {
        lock (gate)
        {
            PendingPlay[] music = null;
            foreach (Voice voice in voices)
                if (voice.Loop && (uint)voice.Id < 3)
                {
                    music ??= new PendingPlay[3];
                    music[voice.Id] = new PendingPlay { Id = voice.Id, Volume = voice.Gain / 32768f, Loop = true, Music = true };
                }
            for (int i = 0; i < pendingPlayCount; i++)
                if (pendingPlays[i].Loop && pendingPlays[i].Music && (uint)pendingPlays[i].Id < 3)
                { music ??= new PendingPlay[3]; music[pendingPlays[i].Id] = pendingPlays[i]; }
            StopAll();
            suspendedMusic = music;
            CloseDevice();
            TrimStoppedMetadata();
        }
    }

    internal void ResumePresentation()
    {
        lock (gate)
        {
            PendingPlay[] music = suspendedMusic; suspendedMusic = null;
            if (music != null) foreach (PendingPlay request in music)
                if (request.Music && request.Loop) Play(request.Id, request.Volume, true, true);
        }
    }

    private void CloseDevice()
    {
        if (device != IntPtr.Zero)
        {
            ClearDeviceQueues();
            waveOutClose(device);
            device = IntPtr.Zero;
        }
        audioSubsystem = false;
    }

    private void TrimStoppedMetadata()
    {
        missing.Clear(); missing.TrimExcess();
        cache.TrimExcess(); loading.TrimExcess(); loadQueue.TrimExcess();
        voices.TrimExcess(); expiredClips.Clear(); expiredClips.TrimExcess();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEHDR
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    private const uint WHDR_DONE = 0x00000001;
    private const uint WHDR_PREPARED = 0x00000002;
    private const uint WAVE_MAPPER = unchecked((uint)-1);

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern int waveOutOpen(out IntPtr hWaveOut, uint uDeviceID, ref WAVEFORMATEX lpFormat, IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern int waveOutPrepareHeader(IntPtr hWaveOut, ref WAVEHDR lpWaveOutHdr, uint uSize);

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern int waveOutUnprepareHeader(IntPtr hWaveOut, ref WAVEHDR lpWaveOutHdr, uint uSize);

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern int waveOutWrite(IntPtr hWaveOut, ref WAVEHDR lpWaveOutHdr, uint uSize);

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern int waveOutReset(IntPtr hWaveOut);

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern int waveOutClose(IntPtr hWaveOut);
}
