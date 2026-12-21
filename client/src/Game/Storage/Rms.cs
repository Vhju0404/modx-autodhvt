using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
public class Rms
{
	private static readonly object CacheLock = new object();
	private static readonly Dictionary<string, sbyte[]> MemRms = new Dictionary<string, sbyte[]>(StringComparer.Ordinal);
	private static bool IsPerAccountKey(string filename)
	{
		if (string.IsNullOrEmpty(filename)) return false;
		if (filename == RMS_acc || filename == RMS_pass || filename == RMS_check || filename == ServerListScreen.RMS_svselect) return true;
		return filename.StartsWith(RMS_userAo, StringComparison.Ordinal);
	}
	private static int imageGeneration;
	internal static int ImageGeneration => System.Threading.Volatile.Read(ref imageGeneration);
	private static readonly Lazy<string> CacheDirectory = new Lazy<string>(() =>
	{
		string path = AppDataPaths.Cache;
		Directory.CreateDirectory(path);
		return path;
	});

	public static string RMS_ResVersion = "ResVersion";

	public static string RMS_clienttype = "clienttype";

	public static string RMS_lastZoomlevel = "lastZoomlevel";

	public static string RMS_userAo = "userAo";

	public static string RMS_acc = "acc";

	public static string RMS_pass = "pass";

	public static string RMS_check = "check";

	public static void saveRMS(string filename, sbyte[] data)
	{
		if (ModKit.ModConfig.ManagedMode && IsPerAccountKey(filename))
		{
			lock (CacheLock)
			{
				if (data == null) MemRms.Remove(filename);
				else MemRms[filename] = (sbyte[])data.Clone();
			}
			return;
		}
		lock (CacheLock)
		{
			__saveRMS(filename, data);
		}
		Image.RmsChanged(filename);
	}

	public static sbyte[] loadRMS(string filename)
	{
		if (ModKit.ModConfig.ManagedMode && IsPerAccountKey(filename))
		{
			lock (CacheLock)
			{
				return MemRms.TryGetValue(filename, out var data) ? (sbyte[])data.Clone() : null;
			}
		}
		lock (CacheLock)
		{
			return __loadRMS(filename);
		}
	}

	internal static string ImageStagingPath()
	{
		string staging = Path.Combine(GetCachePath(), ".image-writes");
		Directory.CreateDirectory(staging);
		return Path.Combine(staging, Guid.NewGuid().ToString("N"));
	}

	internal static bool IsCacheFile(string path) => string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), GetCachePath(), StringComparison.OrdinalIgnoreCase);

	internal static bool SaveImageBytes(string filename, sbyte[] data, int generation, int offset = 0, int prefix = -1)
	{
		if (generation != ImageGeneration) return false;
		string temporary = ImageStagingPath();
		try
		{
			using var png = new MemoryStream((byte[])(object)data, writable: false); png.Position = offset;
			PixelRaster.Compile(png, temporary, data.Length - offset, prefix);
			return CommitImageFile(temporary, filename, generation);
		}
		finally { if (File.Exists(temporary)) File.Delete(temporary); }
	}

	internal static void SaveResource(string filename, sbyte[] data, int offset = 0, int prefix = -1)
	{
		if (data == null) throw new ArgumentNullException(nameof(data));
		if (!PresentationState.Active && MessagePayloadReader.IsPresentationResource(filename, MemoryMarshal.AsBytes(data.AsSpan(offset))))
		{
			PresentationState.ResourcesSkipped(); return;
		}
		if (PngCodec.TryGetSize(MemoryMarshal.AsBytes(data.AsSpan(offset)), out int width, out int height))
		{
			if (Image.Streaming && (width != 1 || height != 1))
			{
				Image.Persist(filename, data, offset, prefix, forceSynchronous: true);
				return;
			}
			if (!PngCodec.ValidateEncoded(MemoryMarshal.AsBytes(data.AsSpan(offset)), out _, out _)) return;
			SaveImageBytes(filename, data, ImageGeneration, offset, prefix);
			Image.RmsChanged(filename);
		}
		else saveRMS(filename, data);
	}

	internal static bool CommitImageFile(string temporary, string filename, int generation)
	{
		lock (CacheLock)
		{
			if (generation != imageGeneration) return false;
			File.Move(temporary, Path.Combine(GetCachePath(), filename), overwrite: true);
			return true;
		}
	}

	internal static byte[] ReadBytes(string filename)
	{
		lock (CacheLock)
		{
			try { return File.ReadAllBytes(Path.Combine(GetCachePath(), filename)); }
			catch (IOException) { return null; }
			catch (UnauthorizedAccessException) { return null; }
		}
	}

	internal static bool TryReadInfo(string filename, out long length, out byte first)
	{
		length = 0; first = 0;
		lock (CacheLock)
		{
			try
			{
				using var stream = new FileStream(Path.Combine(GetCachePath(), filename), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1);
				length = stream.Length;
				int value = stream.ReadByte();
				if (value < 0) return false;
				first = (byte)value;
				PixelRaster.Header header = default;
				int offset = 0;
				bool compact = stream.Length >= 64 && PixelRaster.TryReadHeader(stream, out header);
				if (!compact && stream.Length >= 65) { offset = 1; compact = PixelRaster.TryReadHeader(stream, out header, offset); }
				if (compact)
				{
					length = header.OriginalBytes + offset;
					if (offset == 0) first = 137;
				}
				return true;
			}
			catch (IOException) { return false; }
			catch (UnauthorizedAccessException) { return false; }
		}
	}

	public static string loadRMSString(string fileName)
	{
		sbyte[] array = loadRMS(fileName);
		if (array == null)
		{
			return null;
		}
		try
		{
			if (array.Length < 2) return null;
			int length = unchecked((short)(((byte)array[0] << 8) | (byte)array[1]));
			if (length < 0 || length > array.Length - 2) return null;
			return Encoding.UTF8.GetString(MemoryMarshal.AsBytes(array.AsSpan(2, length)));
		}
		catch (Exception ex)
		{
			Cout.println(ex.StackTrace);
		}
		return null;
	}

	public static byte[] convertSbyteToByte(sbyte[] var)
	{
		byte[] array = new byte[var.Length];
		for (int i = 0; i < var.Length; i++)
		{
			if (var[i] > 0)
			{
				array[i] = (byte)var[i];
			}
			else
			{
				array[i] = (byte)(var[i] + 256);
			}
		}
		return array;
	}

	public static void saveRMSString(string filename, string data)
	{
		try
		{
			int length = Encoding.UTF8.GetByteCount(data);
			if (length > short.MaxValue) throw new InvalidDataException("Cache string is too long.");
			sbyte[] encoded = new sbyte[length + 2];
			encoded[0] = unchecked((sbyte)(length >> 8));
			encoded[1] = unchecked((sbyte)length);
			Encoding.UTF8.GetBytes(data.AsSpan(), MemoryMarshal.AsBytes(encoded.AsSpan(2)));
			saveRMS(filename, encoded);
		}
		catch (Exception ex)
		{
			Cout.println(ex.StackTrace);
		}
	}

	public static int loadRMSInt(string file)
	{
		sbyte[] array = loadRMS(file);
		return (array != null) ? array[0] : (-1);
	}

	public static void saveRMSInt(string file, int x)
	{
		try
		{
			saveRMS(file, new sbyte[1] { (sbyte)x });
		}
		catch (Exception)
		{
		}
	}

	public static string GetCachePath()
	{
		return CacheDirectory.Value;
	}

	private static void __saveRMS(string filename, sbyte[] data)
	{
		if (data == null) throw new ArgumentNullException(nameof(data));
		string path = Path.Combine(GetCachePath(), filename);
		string tmpPath = path + "." + Environment.ProcessId + "." + System.Threading.Thread.CurrentThread.ManagedThreadId + ".tmp";
		try
		{
			using (FileStream stream = new FileStream(tmpPath, FileMode.Create, FileAccess.Write,
				FileShare.None, 1, FileOptions.SequentialScan))
			{
				stream.Write(MemoryMarshal.AsBytes(data.AsSpan()));
			}
			File.Move(tmpPath, path, true);
		}
		catch (IOException)
		{
			try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
		}
		catch (UnauthorizedAccessException)
		{
			try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
		}
	}

	private static sbyte[] __loadRMS(string filename)
	{
		try
		{
			using FileStream stream = new FileStream(Path.Combine(GetCachePath(), filename),
				FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
			if (stream.Length > int.MaxValue) return null;

			sbyte[] data = new sbyte[(int)stream.Length];
			stream.ReadExactly(MemoryMarshal.AsBytes(data.AsSpan()));
			return data;
		}
		catch (Exception)
		{
			return null;
		}
	}

	public static void clearAll()
	{
		lock (CacheLock)
		{
			System.Threading.Interlocked.Increment(ref imageGeneration);
			Image.StorageCleared();
			Cout.LogError3("clean rms");
			FileInfo[] files = new DirectoryInfo(GetCachePath()).GetFiles();
			foreach (FileInfo fileInfo in files)
			{
				if (fileInfo.Name != GameConfig.Version && fileInfo.Name != ServerListScreen.RMS_svselect &&
					fileInfo.Name != RMS_acc && fileInfo.Name != RMS_pass && fileInfo.Name != RMS_check)
				{
					fileInfo.Delete();
					Image.RmsChanged(fileInfo.Name, deleted: true);
				}
			}
		}
	}

	public static void DeleteStorage(string path)
	{
		try
		{
			lock (CacheLock) File.Delete(Path.Combine(GetCachePath(), path));
			Image.RmsChanged(path, deleted: true);
		}
		catch (Exception)
		{
		}
	}

	public static string ByteArrayToString(byte[] ba)
	{
		string text = BitConverter.ToString(ba);
		return text.Replace("-", string.Empty);
	}

	public static byte[] StringToByteArray(string hex)
	{
		int length = hex.Length;
		byte[] array = new byte[length / 2];
		for (int i = 0; i < length; i += 2)
		{
			array[i / 2] = Convert.ToByte(hex.Substring(i, 2), 16);
		}
		return array;
	}

	public static void deleteRecord(string name)
	{
		try
		{
			DeleteStorage(name);
		}
		catch (Exception ex)
		{
			Cout.println("loi xoa RMS --------------------------" + ex.ToString());
		}
	}

	public static void clearRMS()
	{
		deleteRecord("data");
		deleteRecord("dataVersion");
		deleteRecord("map");
		deleteRecord("mapVersion");
		deleteRecord("skill");
		deleteRecord("killVersion");
		deleteRecord("item");
		deleteRecord("itemVersion");
	}

	public static void saveIP(string strID)
	{
		saveRMSString("NRIPlink", strID);
	}

	public static string loadIP()
	{
		string text = loadRMSString("NRIPlink");
		if (text == null)
		{
			return null;
		}
		return text;
	}
}
