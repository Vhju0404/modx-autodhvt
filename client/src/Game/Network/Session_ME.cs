using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
public class Session_ME : ISession
{
	public static FrameMetrics Diagnostics;
	public class Sender
	{
		internal const int MaxQueuedBytes = 1024 * 1024;
		internal const int MaxQueuedMessages = 256;
		private const int MinimumMessageCharge = 64;

		private struct Entry
		{
			internal readonly Message Message;
			internal readonly int Charge;
			internal Entry(Message message, int charge)
			{
				Message = message;
				Charge = charge;
			}
		}

		private readonly Queue<Entry> sendingMessage = new Queue<Entry>();

		private long queuedBytes;
		private int droppedMessages;

		internal int Count
		{
			get { lock (sendingMessage) return sendingMessage.Count; }
		}

		internal long QueuedBytes
		{
			get { lock (sendingMessage) return queuedBytes; }
		}

		internal int Dropped
		{
			get { lock (sendingMessage) return droppedMessages; }
		}

		public void Clear()
		{
			lock (sendingMessage)
			{
				sendingMessage.Clear();
				queuedBytes = 0;
				Monitor.PulseAll(sendingMessage);
			}
		}

		public bool AddMessage(Message message)
		{
			if (message == null) return false;
			if (PresentationState.BlockRequest(message)) return false;
			int payload = message.OutgoingBytes;
			int charge = payload < MinimumMessageCharge ? MinimumMessageCharge : payload;
			lock (sendingMessage)
			{
				if (!connected || PresentationState.BlockRequest(message)) return false;
				if (sendingMessage.Count >= MaxQueuedMessages || queuedBytes + charge > MaxQueuedBytes)
				{
					droppedMessages++;
					if (droppedMessages == 1 || (droppedMessages & 63) == 0)
						Res.outz("send queue full, drop command " + message.command);
					return false;
				}
				sendingMessage.Enqueue(new Entry(message, charge));
				queuedBytes += charge;
				Monitor.Pulse(sendingMessage);
				return true;
			}
		}

		public void Signal()
		{
			lock (sendingMessage) Monitor.PulseAll(sendingMessage);
		}

		internal void DropVisualRequests()
		{
			lock (sendingMessage)
			{
				int count = sendingMessage.Count;
				for (int i = 0; i < count; i++)
				{
					Entry entry = sendingMessage.Dequeue();
					if (PresentationState.BlockRequest(entry.Message)) queuedBytes -= entry.Charge;
					else sendingMessage.Enqueue(entry);
				}
				if (sendingMessage.Count == 0) sendingMessage.TrimExcess();
				Monitor.PulseAll(sendingMessage);
			}
		}

		public void run(int generation, BinaryWriter output)
		{
			sbyte cursor = 0;
			sbyte[] cipher = null;
			while (connected && generation == recieveMsg.Generation)
			{
				try
				{
					Entry entry;
					lock (sendingMessage)
					{
						while (connected && generation == recieveMsg.Generation && (!getKeyComplete || sendingMessage.Count == 0))
							Monitor.Wait(sendingMessage);
						if (!connected || generation != recieveMsg.Generation) break;
						entry = sendingMessage.Dequeue();
						queuedBytes -= entry.Charge;
					}
					cipher ??= key;
					if (PresentationState.BlockRequest(entry.Message)) continue;
					if (generation != recieveMsg.Generation) break;
					MessageFrameWriter.Write(output.BaseStream, entry.Message.command, entry.Message.getData(), true, cipher, ref cursor);
					output.Flush();
					sendByteCount += 5 + entry.Message.OutgoingBytes;
				}
				catch (Exception)
				{
					if (connected && generation == recieveMsg.Generation) Res.outz("error send message! ");
				}
			}
		}
	}

        private class MessageCollector
        {
                private readonly int generation;
		private readonly BinaryReader dis;
		private sbyte[] key;
		private sbyte curR;
		private bool getKeyComplete;

                public MessageCollector(int generation)
                {
                        this.generation = generation;
			dis = Session_ME.dis;
                }

                public void run()
                {
			try
			{
				while (connected && generation == recieveMsg.Generation)
				{
					NetworkMessageQueue<Message>.Reservation reservation = null;
					Message message = readMessage(generation, out reservation);
					if (ReferenceEquals(message, MessagePayloadReader.Discarded)) continue;
					if (message == null)
					{
						reservation?.Dispose();
						break;
					}
					try
					{
						if (generation != recieveMsg.Generation) { message.cleanup(); reservation?.Dispose(); break; }
						if (message.command == -27)
						{
							getKey(message);
							message.cleanup();
							reservation?.Dispose();
							reservation = null;
						}
						else
						{
							onRecieveMsg(message, generation, reservation);
							reservation = null;
						}
					}
					catch (Exception)
					{
						reservation?.Dispose();
						reservation = null;
						Cout.println("LOI NHAN  MESS THU 1");
					}
				}
			}
			catch (Exception)
			{
				
				
			}
			FailNetwork(generation, currentTimeMillis() - timeConnected > 500 ? 3 : 2);
		}

		private void getKey(Message message)
		{
			try
			{
				sbyte b = message.reader().readSByte();
				key = new sbyte[b];
				for (int i = 0; i < b; i++)
				{
					key[i] = message.reader().readSByte();
				}
				for (int j = 0; j < key.Length - 1; j++)
				{
					ref sbyte reference = ref key[j + 1];
					reference ^= key[j];
				}
				getKeyComplete = true;
				lock (networkGate)
				{
					if (!connected || generation != recieveMsg.Generation) return;
					Session_ME.key = key;
					Session_ME.getKeyComplete = true;
					sender.Signal();
				}
				string secondaryHost = message.reader().readUTF();
				int secondaryPort = message.reader().readInt();
				bool secondary = message.reader().readByte() != 0;
				lock (networkGate)
				{
					if (!connected || generation != recieveMsg.Generation) return;
					pendingSecondaryHost = secondaryHost;
					pendingSecondaryPort = secondaryPort;
					pendingSecondary = secondary;
				}
			}
			catch (Exception)
			{
			}
		}

		private Message readMessage2(sbyte cmd, int generation, out NetworkMessageQueue<Message>.Reservation reservation)
		{
			reservation = null;
			int num = readKey(dis.ReadSByte()) + 128;
			int num2 = readKey(dis.ReadSByte()) + 128;
			int num3 = readKey(dis.ReadSByte()) + 128;
			int num4 = (num3 * 256 + num2) * 256 + num;
			if (!PresentationState.Active && PresentationState.IsVisualReply(cmd))
			{
				MessagePayloadReader.DiscardPayload(dis.BaseStream, num4);
				if (getKeyComplete) curR = (sbyte)((curR + num4 % key.Length) % key.Length);
				recvByteCount += 5 + num4;
				return MessagePayloadReader.Discarded;
			}
			reservation = recieveMsg.Reserve(generation, num4);
			if (reservation == null) return null;
			if (!PresentationState.Active && cmd == 11)
			{
				Message mob = MessagePayloadReader.ReadHiddenMob(dis.BaseStream, num4, getKeyComplete, key, ref curR);
				recvByteCount += 5 + num4; return mob;
			}
			if (!PresentationState.Active && cmd == -74)
			{
				Message resource = MessagePayloadReader.ReadHiddenResource(dis.BaseStream, num4, getKeyComplete, key, ref curR);
				recvByteCount += 5 + num4;
				if (ReferenceEquals(resource, MessagePayloadReader.Discarded)) { reservation.Dispose(); reservation = null; }
				return resource;
			}
			sbyte[] array = MessagePayloadReader.ReadPayload(dis.BaseStream, num4);
			recvByteCount += 5 + num4;
			if (getKeyComplete)
			{
				for (int i = 0; i < array.Length; i++)
				{
					array[i] = readKey(array[i]);
				}
			}
			return new Message(cmd, array);
		}

		private sbyte readKey(sbyte value)
		{
			sbyte decoded = (sbyte)((key[curR] & 255) ^ (value & 255));
			curR = (sbyte)((curR + 1) % key.Length);
			return decoded;
		}

		private Message readMessage(int generation, out NetworkMessageQueue<Message>.Reservation reservation)
		{
			reservation = null;
			try
			{
				sbyte b = dis.ReadSByte();
				if (getKeyComplete)
				{
					b = readKey(b);
				}
				if (b == -32 || b == -66 || b == 11 || b == -67 || b == -74 || b == -87 || b == 66 || b == 12)
				{
					return readMessage2(b, generation, out reservation);
				}
				int num;
				if (getKeyComplete)
				{
					sbyte b2 = dis.ReadSByte();
					sbyte b3 = dis.ReadSByte();
					num = ((readKey(b2) & 0xFF) << 8) | (readKey(b3) & 0xFF);
				}
				else
				{
					sbyte b4 = dis.ReadSByte();
					sbyte b5 = dis.ReadSByte();
					num = (b4 & 0xFF00) | (b5 & 0xFF);
				}
				if (!PresentationState.Active && PresentationState.IsVisualReply(b))
				{
					MessagePayloadReader.DiscardPayload(dis.BaseStream, num);
					if (getKeyComplete) curR = (sbyte)((curR + num % key.Length) % key.Length);
					recvByteCount += 5 + num; return MessagePayloadReader.Discarded;
				}
				reservation = recieveMsg.Reserve(generation, num);
				if (reservation == null) return null;
				if (!PresentationState.Active && b == -85)
				{
					Message captcha = MessagePayloadReader.ReadHiddenCaptcha(dis.BaseStream, num, getKeyComplete, key, ref curR);
					recvByteCount += 5 + num; return captcha;
				}
				sbyte[] array = MessagePayloadReader.ReadPayload(dis.BaseStream, num);
				recvByteCount += 5 + num;
				if (getKeyComplete)
				{
					for (int i = 0; i < array.Length; i++)
					{
						array[i] = readKey(array[i]);
					}
				}
				return new Message(b, array);
			}
			catch (Exception)
			{
				reservation?.Dispose();
				reservation = null;
				
			}
			return null;
		}
	}

	protected static Session_ME instance = new Session_ME();

	private static NetworkStream dataStream;

	private static BinaryReader dis;

	private static BinaryWriter dos;

	public static IMessageHandler messageHandler;

	public static bool isMainSession = true;

	private static TcpClient sc;

	public static volatile bool connected;

	public static bool connecting;

	private static Sender sender = new Sender();

	public static Thread initThread;

	public static Thread collectorThread;

	public static Thread sendThread;

	public static int sendByteCount;

	public static int recvByteCount;

	private static volatile bool getKeyComplete;
	internal static bool HandshakeComplete => getKeyComplete;
	internal static string ConnectedHost { get; private set; }
	internal static int ConnectedPort { get; private set; }

	public static sbyte[] key = null;

	private static int timeConnected;

	public static string strRecvByteCount = string.Empty;

	public static bool isCancel;

	private long timeWaitConnect;

	public static int count;

	private static readonly NetworkMessageQueue<Message> recieveMsg = new NetworkMessageQueue<Message>();
	private static readonly object networkGate = new();
	private static int pendingLifecycle;
	private static string pendingSecondaryHost;
	private static int pendingSecondaryPort;
	private static bool pendingSecondary;

	public Session_ME()
	{
		
	}

	public void clearSendingMessage()
	{
		sender.Clear();
	}

	public static Session_ME gI()
	{
		if (instance == null)
		{
			instance = new Session_ME();
		}
		return instance;
	}

	public bool isConnected()
	{
		return connected && sc != null && dis != null;
	}

	public void setHandler(IMessageHandler msgHandler)
	{
		messageHandler = msgHandler;
	}

	public void connect(string host, int port)
	{
		lock (networkGate)
		{
			if (connected || connecting || mSystem.currentTimeMillis() < timeWaitConnect) return;
			timeWaitConnect = mSystem.currentTimeMillis() + 50;
			TcpClient socket = PrepareConnect();
			int generation = recieveMsg.Generation;
			if (isMainSession) ServerListScreen.testConnect = -1;
			initThread = new Thread(() => NetworkInit(socket, host, port, generation)) { IsBackground = true };
			initThread.Start();
		}
	}

	private static TcpClient PrepareConnect()
	{
		cleanNetwork();
		TcpClient socket = new();
		sc = socket;
		connecting = true;
		isCancel = false;
		return socket;
	}

	private static void NetworkInit(TcpClient socket, string host, int port, int generation)
	{
		try
		{
			ConnectSocket(socket, host, port, generation);
		}
		catch (Exception)
		{
			FailNetwork(generation, 2);
		}
		finally
		{
			lock (networkGate) if (ReferenceEquals(initThread, Thread.CurrentThread)) initThread = null;
		}
	}

	public void doConnect(string host, int port)
	{
		TcpClient socket; int generation;
		lock (networkGate) { socket = PrepareConnect(); generation = recieveMsg.Generation; }
		try { ConnectSocket(socket, host, port, generation); }
		catch { FailNetwork(generation, 2); throw; }
	}

	private static void ConnectSocket(TcpClient socket, string host, int port, int generation)
	{
		NetworkStream stream = null; BinaryReader input = null; BinaryWriter output = null;
		bool published = false;
		try
		{
			ModKit.ModProxy.Connect(socket, host, port);
			try { socket.NoDelay = true; } catch { }
			stream = socket.GetStream();
			input = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
			output = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
			sbyte cursor = 0;
			MessageFrameWriter.Write(stream, -27, null, false, null, ref cursor);
			lock (networkGate)
			{
				if (generation != recieveMsg.Generation || !ReferenceEquals(sc, socket)) return;
				dataStream = stream; dis = input; dos = output;
				connected = true; connecting = false;
				ConnectedHost = host;
				ConnectedPort = port;
				timeConnected = currentTimeMillis(); sendByteCount += 5;
				pendingLifecycle = 1;
				published = true;
				sendThread = new Thread(() => sender.run(generation, output)) { IsBackground = true };
				MessageCollector collector = new(generation);
				collectorThread = new Thread(collector.run) { IsBackground = true };
				sendThread.Start(); collectorThread.Start();
			}
		}
		finally
		{
			if (!published)
			{
				socket.Dispose();
			}
		}
	}

	public void sendMessage(Message message)
	{
		count++;
		if (mSystem.isTest) Res.outz("SEND MSG: " + message.command);
		sender.AddMessage(message);
	}

	internal static Sender OutgoingSender => sender;
	internal static bool HasIncoming => recieveMsg.TryPeek(out _);
	internal static (int Count, long ChargedBytes, int ReservedCount, long ReservedBytes) IncomingMemory => recieveMsg.GetMemorySnapshot();
	internal static void DropVisualReplies() => recieveMsg.RemoveWhere(PresentationState.ShouldDiscardReply, message => message.cleanup());

        public static void onRecieveMsg(Message msg)
        {
                onRecieveMsg(msg, recieveMsg.Generation, null);
        }

        private static void onRecieveMsg(Message msg, int generation, NetworkMessageQueue<Message>.Reservation reservation)
        {
                if (generation != recieveMsg.Generation || !PresentationState.Active && PresentationState.ShouldDiscardReply(msg))
                {
                        reservation?.Dispose();
                        msg?.cleanup();
                        return;
                }
                if (Thread.CurrentThread.Name == GameApplication.mainThreadName)
                {
                        try { messageHandler.onMessage(msg); }
                        finally { reservation?.Dispose(); msg.ReleaseIncoming(); }
                }
                else if (reservation != null)
                {
                        if (!reservation.Commit(msg)) msg?.cleanup();
                }
                else
                {
                        int payloadLength = msg?.IncomingBytes ?? 0;
                        if (!recieveMsg.Enqueue(msg, generation, payloadLength)) msg?.cleanup();
                }
	}

	public static void update()
	{
		lock (networkGate)
		{
			int lifecycle = pendingLifecycle; pendingLifecycle = 0;
			if (lifecycle == 1) messageHandler?.onConnectOK(isMainSession);
			else if (lifecycle == 2 || lifecycle == 3)
			{
				if (isMainSession) ServerListScreen.testConnect = 0;
				Controller.isGet_CLIENT_INFO = false;
				if (lifecycle == 2) messageHandler?.onConnectionFail(isMainSession);
				else messageHandler?.onDisconnected(isMainSession);
				ModKit.ModHost.OnDisconnected(isMainSession);
			}
			if (pendingSecondaryHost != null)
			{
				GameConfig.SecondaryServerIp = pendingSecondaryHost; pendingSecondaryHost = null;
				GameConfig.SecondaryServerPort = pendingSecondaryPort;
				GameConfig.ConnectSecondary = pendingSecondary;
				if (isMainSession && pendingSecondary) GameCanvas.connect2();
			}
		}
		while (recieveMsg.TryPeek(out Message message))
		{
			if (Controller.isStopReadMessage)
			{
				break;
			}
			if (message == null)
			{
                                recieveMsg.RemoveHead(message);
				break;
			}
			long packetStart = Diagnostics == null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
			try
			{
				if (PresentationState.Active || !PresentationState.ShouldDiscardReply(message)) messageHandler.onMessage(message);
				if (Diagnostics != null) Diagnostics.AddPacket("main", message.command,
					System.Diagnostics.Stopwatch.GetTimestamp() - packetStart);
			}
			finally
			{
				recieveMsg.RemoveHead(message);
				message.ReleaseIncoming();
			}
		}
	}

	public void close()
	{
		cleanNetwork();
		if (isMainSession) ServerListScreen.testConnect = 0;
		Controller.isGet_CLIENT_INFO = false;
	}

	private static void cleanNetwork()
	{
		lock (networkGate)
		{
			connected = false; connecting = false; isCancel = true;
			ConnectedHost = null; ConnectedPort = 0;
			key = null; getKeyComplete = false;
			pendingLifecycle = 0; pendingSecondaryHost = null;
			recieveMsg.Reset(message => message?.ReleaseQueuedResources());
			sender.Clear();
			sender.Signal();
			TcpClient socket = sc; NetworkStream stream = dataStream;
			sc = null; dataStream = null; dis = null; dos = null;
			sendThread = null; initThread = null; collectorThread = null;
			try { socket?.Dispose(); } catch (IOException) { }
			try { stream?.Dispose(); } catch (IOException) { }
		}
	}

	private static void FailNetwork(int generation, int lifecycle)
	{
		lock (networkGate)
		{
			if (generation != recieveMsg.Generation) return;
			cleanNetwork(); pendingLifecycle = lifecycle;
		}
	}

	public static int currentTimeMillis()
	{
		return Environment.TickCount;
	}

	public static byte convertSbyteToByte(sbyte var)
	{
		if (var > 0)
		{
			return (byte)var;
		}
		return (byte)(var + 256);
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

	public bool isCompareIPConnect()
	{
		return true;
	}
}
