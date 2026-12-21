public class TransportScr : mScreen, IActionListener
{
	public static TransportScr instance;

	public static Image ship;

	public static Image taungam;

	public sbyte type;

	public int speed = 5;

	public int[] posX;

	public int[] posY;

	public int[] posX2;

	public int[] posY2;

	private int cmx;

	private int n = 20;

	public short time;

	public short maxTime;

	public long last;

	public long curr;

	private bool isSpeed;

	private bool transNow;

	private int currSpeed;

	private long startedAtMs;

	public static bool FastFreeFinish = true;

	public static bool ShouldFinishTransport(sbyte type, short maxTime, long elapsedMs, bool isSpeed, int currSpeed, int screenW)
	{
		if (isSpeed)
			return currSpeed >= screenW / 2 + 30;
		if (FastFreeFinish)
		{
			if (type == 0)
			{
				// TeaMobi tự chuyển map miễn phí sau ~maxTime+5s (đo thực tế 65.35s cho maxTime=60).
				// Không bao giờ gửi cmd=-105 sớm cho type==0 (sẽ trừ 1 ngọc); chỉ fallback ở maxTime+15s cho server phụ.
				long waitMs = maxTime > 0 ? (long)maxTime * 1000L + 15000L : 15000L;
				if (elapsedMs >= waitMs) return true;
				return false;
			}
			if (elapsedMs >= 600L)
				return true;
		}
		return currSpeed >= screenW / 2 + 30;
	}

	public TransportScr()
	{
		posX = new int[n];
		posY = new int[n];
		for (int i = 0; i < n; i++)
		{
			posX[i] = Res.random(0, GameCanvas.w);
			posY[i] = i * (GameCanvas.h / n);
		}
		posX2 = new int[n];
		posY2 = new int[n];
		for (int j = 0; j < n; j++)
		{
			posX2[j] = Res.random(0, GameCanvas.w);
			posY2[j] = j * (GameCanvas.h / n);
		}
	}

	public static TransportScr gI()
	{
		if (instance == null)
		{
			instance = new TransportScr();
		}
		return instance;
	}

	public override void switchToMe()
	{
		if (!Teleport.SkipSpaceship)
		{
			if (ship == null)
			{
				ship = GameCanvas.loadImage("/mainImage/myTexture2dfutherShip.png");
			}
			if (taungam == null)
			{
				taungam = GameCanvas.loadImage("/mainImage/taungam.png");
			}
		}
		isSpeed = false;
		transNow = false;
		startedAtMs = mSystem.currentTimeMillis();
		if (Char.myCharz().checkLuong() > 0 && type == 0)
		{
			center = new Command(mResources.faster, this, 1, null);
		}
		else
		{
			center = null;
		}
		currSpeed = 0;
		base.switchToMe();
	}

	public override void paint(mGraphics g)
	{
		if (Teleport.SkipSpaceship)
		{
			g.setColor(0);
			g.fillRect(0, 0, GameCanvas.w, GameCanvas.h);
			base.paint(g);
			return;
		}
		g.setColor((type != 0) ? 3056895 : 0);
		g.fillRect(0, 0, GameCanvas.w, GameCanvas.h);
		for (int i = 0; i < n; i++)
		{
			g.setColor((type != 0) ? 11140863 : 14802654);
			g.fillRect(posX[i], posY[i], 10, 2);
		}
		if (type == 0 && ship != null)
		{
			g.drawRegion(ship, 0, 0, 72, 95, 7, cmx + currSpeed, GameCanvas.h / 2, 3);
		}
		if (type == 1 && taungam != null)
		{
			g.drawRegion(taungam, 0, 0, 144, 79, 2, cmx + currSpeed, GameCanvas.h / 2, 3);
		}
		for (int j = 0; j < n; j++)
		{
			g.setColor((type != 0) ? 7536127 : 14935011);
			g.fillRect(posX2[j], posY2[j], 18, 3);
		}
		base.paint(g);
	}

	public override void update()
	{
		if (type == 0)
		{
			if (!isSpeed)
			{
				currSpeed = maxTime > 0 ? GameCanvas.w / 2 * time / maxTime : GameCanvas.w / 2 + 30;
			}
		}
		else
		{
			currSpeed += 2;
		}
		Controller.isStopReadMessage = false;
		if (!Teleport.SkipSpaceship)
		{
			cmx = (((GameCanvas.w / 2 + cmx) / 2 + cmx) / 2 + cmx) / 2;
			if (type == 1)
			{
				cmx = 0;
			}
			for (int i = 0; i < n; i++)
			{
				posX[i] -= speed / 2;
				if (posX[i] < -20)
				{
					posX[i] = GameCanvas.w;
				}
			}
			for (int j = 0; j < n; j++)
			{
				posX2[j] -= speed;
				if (posX2[j] < -20)
				{
					posX2[j] = GameCanvas.w;
				}
			}
			if (GameCanvas.gameTick % 3 == 0)
			{
				speed += ((!isSpeed) ? 1 : 2);
			}
			if (speed > ((!isSpeed) ? 25 : 80))
			{
				speed = ((!isSpeed) ? 25 : 80);
			}
		}
		curr = mSystem.currentTimeMillis();
		if (startedAtMs <= 0) startedAtMs = curr;
		if (curr - last >= 1000)
		{
			time++;
			last = curr;
		}
		if (isSpeed)
		{
			currSpeed += 3;
		}
		if (!transNow && ShouldFinishTransport(type, maxTime, curr - startedAtMs, isSpeed, currSpeed, GameCanvas.w))
		{
			transNow = true;
			Service.gI().transportNow();
		}
		base.update();
	}

	public override void updateKey()
	{
		base.updateKey();
	}

	public void perform(int idAction, object p)
	{
		if (idAction == 1)
		{
			GameCanvas.startYesNoDlg(mResources.fasterQuestion, new Command(mResources.YES, this, 2, null), new Command(mResources.NO, this, 3, null));
		}
		if (idAction == 2 && Char.myCharz().checkLuong() > 0)
		{
			isSpeed = true;
			GameCanvas.endDlg();
			center = null;
		}
		if (idAction == 3)
		{
			GameCanvas.endDlg();
		}
	}
}
