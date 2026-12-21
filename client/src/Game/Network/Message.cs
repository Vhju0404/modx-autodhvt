public class Message
{
	public sbyte command;

	private myReader dis;

	private myWriter dos;
	private bool deferredIncoming;
	internal bool LogicTemplateRequest;
	internal bool IsDummyAck;
	private CaptchaImageTransport captchaImage;
	internal CaptchaImageTransport CaptchaImage => System.Threading.Volatile.Read(ref captchaImage);
	internal int IncomingBytes => (dis?.buffer?.Length ?? 0) + (CaptchaImage?.InputLength ?? 0);
	internal void AttachCaptchaImage(CaptchaImageTransport image)
		=> System.Threading.Interlocked.Exchange(ref captchaImage, image)?.Dispose();
	internal CaptchaImageTransport TakeCaptchaImage() => System.Threading.Interlocked.Exchange(ref captchaImage, null);
	internal void ReleaseQueuedResources() => TakeCaptchaImage()?.Dispose();

	public Message(int command)
	{
		this.command = (sbyte)command;
		dos = new myWriter();
	}

	public Message()
	{
		dos = new myWriter();
	}

	public Message(sbyte command)
	{
		this.command = command;
		dos = new myWriter();
	}

	public Message(sbyte command, sbyte[] data)
	{
		this.command = command;
		dis = new myReader(data);
	}

	public int OutgoingBytes
	{
		get
		{
			if (dos != null) return dos.Size;
			if (dis != null && dis.buffer != null) return dis.buffer.Length;
			return 0;
		}
	}

	public sbyte[] getData()
	{
		return dos.getData();
	}

	public myReader reader()
	{
		return dis;
	}

	public myWriter writer()
	{
		return dos;
	}

	public int readInt3Byte()
	{
		return dis.readInt();
	}

	public void cleanup()
	{
		ReleaseQueuedResources();
		if (dis != null) dis.buffer = null;
		dis = null;
		deferredIncoming = false;
	}
	internal void ReplaceIncomingData(sbyte[] data) { dis = new myReader(data); }

	internal void RetainIncoming() { deferredIncoming = true; }
	internal void ReleaseIncoming() { if (!deferredIncoming) cleanup(); }
}
