public class MobCapcha
{
	public static Image imgMob;

	public static int cmtoY;

	public static int cmy;

	public static int cmdy;

	public static int cmvy;

	public static int cmyLim;

	public static int cmtoX;

	public static int cmx;

	public static int cmdx;

	public static int cmvx;

	public static int cmxLim;

	public static bool explode;

	public static int delay;

	public static bool isCreateMob;

	public static int tF;

	public static int f;

	public static int dir;

	public static bool isAttack;
	private static int xForPaint, yForPaint, frameForPaint, dirForPaint;
	private static bool framePrepared, creationForPaint;
	private static int creationGeneration;
	private static CaptchaImageTransport challengeImage;
	internal static void ReplaceChallengeImage(CaptchaImageTransport image)
	{
		challengeImage?.Dispose(); challengeImage = image; GameScr.imgCapcha = null;
		BeginSceneFrame();
	}
	internal static void ReleaseChallengeImage() => ReplaceChallengeImage(null);
	internal static Image DemandChallengeImage()
		=> GameScr.imgCapcha = challengeImage?.DemandImage() ?? GameScr.imgCapcha;

	public static void init()
	{
		imgMob = GameCanvas.loadImage("/mainImage/myTexture2dmobCapcha.png");
	}
	internal static void UpdateChallenge(GameScr screen)
	{
		if (!explode || screen == null) return;
		explode = false; isAttack = false; delay = 0;
		if (PresentationState.Active)
			EffecMn.addEff(new Effect(18, cmx + GameScr.cmx, cmy + GameScr.cmy, 2, 10, -1));
		screen.mobCapcha = null; ReleaseChallengeImage();
		cmtoX = -GameScr.cmx; cmtoY = -GameScr.cmy;
	}

	internal static void BeginSceneFrame()
	{
		framePrepared = creationForPaint = false;
	}

	internal static void AdvanceSceneFrame(int x, int y)
	{
		if (!isAttack)
		{
			if (GameCanvas.gameTick % 3 == 0)
			{
				if (Char.myCharz().cdir == 1)
				{
					cmtoX = x - 20 - GameScr.cmx;
				}
				if (Char.myCharz().cdir == -1)
				{
					cmtoX = x + 20 - GameScr.cmx;
				}
			}
			cmtoY = Char.myCharz().cy - 40 - GameScr.cmy;
		}
		else
		{
			delay++;
			if (delay == 5)
			{
				isAttack = false;
				delay = 0;
			}
			cmtoX = x - GameScr.cmx;
			cmtoY = y - GameScr.cmy;
		}
		if (cmx > x - GameScr.cmx)
		{
			dir = -1;
		}
		else
		{
			dir = 1;
		}
		xForPaint = cmx; yForPaint = cmy; frameForPaint = f; dirForPaint = dir;
		framePrepared = true;
		if (isCreateMob)
		{
			isCreateMob = false;
			creationForPaint = PresentationState.Active;
			creationGeneration = PresentationState.Generation;
		}
		moveCamera();
	}

	public static void paint(mGraphics g, int x, int y)
	{
		int px = framePrepared ? xForPaint : cmx;
		int py = framePrepared ? yForPaint : cmy;
		int pf = framePrepared ? frameForPaint : f;
		int pd = framePrepared ? dirForPaint : dir;
		g.drawImage(DemandChallengeImage(), px, py - 40, 3);
		PopUp.paintPopUp(g, px - 25, py - 70, 50, 20, 16777215, isButton: false);
		mFont.tahoma_7b_dark.drawString(g, GameScr.gI().keyInput, px, py - 65, 2);
		if (creationForPaint)
		{
			creationForPaint = false;
			if (PresentationState.Active && creationGeneration == PresentationState.Generation)
				EffecMn.addEff(new Effect(18, px + GameScr.cmx, py + GameScr.cmy, 2, 10, -1));
		}
		g.drawRegion(imgMob, 0, pf * 40, 40, 40, (pd != 1) ? 2 : 0, px, py + 3 + ((GameCanvas.gameTick % 10 > 5) ? 1 : 0), 3);
	}

	public static void moveCamera()
	{
		if (cmy != cmtoY)
		{
			cmvy = cmtoY - cmy << 2;
			cmdy += cmvy;
			cmy += cmdy >> 4;
			cmdy &= 15;
		}
		if (cmx != cmtoX)
		{
			cmvx = cmtoX - cmx << 2;
			cmdx += cmvx;
			cmx += cmdx >> 4;
			cmdx &= 15;
		}
		tF++;
		if (tF == 5)
		{
			tF = 0;
			f++;
			if (f > 2)
			{
				f = 0;
			}
		}
	}
}
