using System;
using System.IO;
using System.Threading;

internal sealed class CaptchaImageTransport : IDisposable
{
	private readonly object gate = new();
	private FileStream file;
	private Image image;
	private bool compact, invalid;
	private long charge;
	private long retryAt;
	private static int files;
	private static long transportBytes, compactBytes, failures;
	internal readonly int InputLength;
	internal string FilePath { get; private set; }
	internal bool IsCompact { get { lock (gate) return compact; } }
	internal static (int Files, long TransportBytes, long CompactBytes, long Failures) GetMemorySnapshot()
		=> (Volatile.Read(ref files), Interlocked.Read(ref transportBytes), Interlocked.Read(ref compactBytes), Interlocked.Read(ref failures));

	private CaptchaImageTransport(FileStream file, int length)
	{
		this.file = file; FilePath = file.Name; InputLength = length; charge = length;
		Interlocked.Increment(ref files); Interlocked.Add(ref transportBytes, charge);
	}
	~CaptchaImageTransport() { CloseFile(); }
	private static string NewPath()
	{
		string directory = Path.Combine(AppDataPaths.Root, ".protocol-transport");
		Directory.CreateDirectory(directory);
		return Path.Combine(directory, Guid.NewGuid().ToString("N"));
	}
	internal static CaptchaImageTransport TryCreate(int length)
	{
		if (length == 0) return null;
		if (length < 0 || length > ushort.MaxValue) throw new InvalidDataException("Invalid captcha transport length.");
		try
		{
			return new(new FileStream(NewPath(), FileMode.CreateNew, FileAccess.ReadWrite,
				FileShare.Read | FileShare.Delete, 1, FileOptions.DeleteOnClose), length);
		}
		catch (IOException ex) { ReportFailure(ex); }
		catch (UnauthorizedAccessException ex) { ReportFailure(ex); }
		return null;
	}
	internal static CaptchaImageTransport FromBytes(ReadOnlySpan<byte> bytes)
	{
		CaptchaImageTransport result = TryCreate(bytes.Length);
		if (result != null && !result.TryWrite(bytes)) return null;
		return result;
	}
	internal bool TryWrite(ReadOnlySpan<byte> bytes)
	{
		try { file.Write(bytes); return true; }
		catch (IOException ex) { ReportFailure(ex); }
		catch (UnauthorizedAccessException ex) { ReportFailure(ex); }
		Dispose(); return false;
	}
	internal byte[] ReadRawBytes()
	{
		lock (gate)
		{
			if (file == null || invalid || compact || InputLength <= 0) return null;
			try
			{
				file.Position = 0;
				byte[] buf = new byte[InputLength];
				int off = 0;
				while (off < buf.Length)
				{
					int n = file.Read(buf, off, buf.Length - off);
					if (n <= 0) return null;
					off += n;
				}
				file.Position = 0;
				return buf;
			}
			catch (IOException ex) { ReportFailure(ex); }
			catch (UnauthorizedAccessException ex) { ReportFailure(ex); }
			return null;
		}
	}
	private static void ReportFailure(Exception ex)
	{
		Interlocked.Increment(ref failures);
		Cout.LogError("Captcha transport: " + ex.Message);
	}

	internal Image DemandImage()
	{
		if (!PresentationState.Active) return null;
		int generation = PresentationState.Generation;
		lock (gate)
		{
			if (file == null || invalid || Environment.TickCount64 < retryAt) return null;
			if (compact) return image;
			string temporary = null;
			FileStream converted = null;
			try
			{
				file.Position = 0;
				temporary = NewPath();
				PixelRaster.Compile(file, temporary, InputLength, presentationGeneration: generation);
				PresentationState.CheckGeneration(generation);
				converted = new FileStream(temporary, FileMode.Open, FileAccess.Read,
					FileShare.Read | FileShare.Delete, 1, FileOptions.DeleteOnClose);
				Image accepted = Image.FromFile(temporary);
				PresentationState.CheckGeneration(generation);
				if (accepted == null || !accepted.HasUsablePixels) throw new InvalidDataException("Invalid captcha image.");
				file.Dispose(); file = converted; converted = null;
				FilePath = temporary; temporary = null; image = accepted;
				Interlocked.Add(ref transportBytes, -charge);
				charge = file.Length; Interlocked.Add(ref compactBytes, charge); compact = true;
				return image;
			}
			catch (OperationCanceledException) { }
			catch (EndOfStreamException ex) { ReportFailure(ex); invalid = true; CloseFile(); }
			catch (InvalidDataException ex) { ReportFailure(ex); invalid = true; CloseFile(); }
			catch (IOException ex) { ReportFailure(ex); retryAt = Environment.TickCount64 + 1000; }
			catch (UnauthorizedAccessException ex) { ReportFailure(ex); retryAt = Environment.TickCount64 + 1000; }
			finally
			{
				converted?.Dispose();
				if (temporary != null)
					try { File.Delete(temporary); }
					catch (IOException) { }
					catch (UnauthorizedAccessException) { }
			}
			return null;
		}
	}
	private void CloseFile()
	{
		if (file == null) return;
		image?.InvalidatePixels(); image = null;
		file.Dispose(); file = null;
		if (compact) Interlocked.Add(ref compactBytes, -charge);
		else Interlocked.Add(ref transportBytes, -charge);
		Interlocked.Decrement(ref files); charge = 0;
	}
	public void Dispose() { lock (gate) CloseFile(); GC.SuppressFinalize(this); }
}
