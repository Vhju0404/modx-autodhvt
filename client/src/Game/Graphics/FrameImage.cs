using System;

public class FrameImage
{
	private MainImage liveMainImage;
	public int frameWidth;

	public int frameHeight;

	public int nFrame;

	public Image imgFrame;

	public int Id = -1;

	public int numWidth;

	public int numHeight;

	public FrameImage(int ID)
	{
		Id = ID;
		if ((uint)ID < (uint)Effect_End.arrInfoEff.Length)
		{
			frameWidth = Effect_End.arrInfoEff[ID][0];
			frameHeight = Effect_End.arrInfoEff[ID][1] / Effect_End.arrInfoEff[ID][2];
			nFrame = Effect_End.arrInfoEff[ID][2];
		}
		if (PresentationState.Active) imgFrame = Effect_End.getImage(ID);
	}

	public FrameImage(Image img, int width, int height)
	{
		if (img != null)
		{
			imgFrame = img;
			frameWidth = width;
			frameHeight = height;
			nFrame = img.getHeight() / height;
			if (nFrame < 1)
			{
				nFrame = 1;
			}
		}
	}

	public FrameImage(MainImage mainImage)
	{
		liveMainImage = mainImage;
		RefreshLiveMetadata();
	}

	public FrameImage(Image img, int numW, int numH, int numNull)
	{
		if (img != null)
		{
			imgFrame = img;
			numWidth = numW;
			numHeight = numH;
			frameWidth = imgFrame.getWidth() / numW;
			frameHeight = imgFrame.getHeight() / numH;
			nFrame = numW * numH - numNull;
		}
	}

	public void drawFrame(int idx, int x, int y, int trans, int anchor, mGraphics g)
	{
		try
		{
			if (!PresentationState.Active) return;
			if (Id >= 0 && imgFrame?.HasUsablePixels != true) imgFrame = Effect_End.getImage(Id);
			ImgByName.Demand(liveMainImage);
			if (liveMainImage != null && !RefreshLiveMetadata()) return;
			if (imgFrame != null)
			{
				if (idx > nFrame)
				{
					idx = nFrame;
				}
				int num = idx * frameHeight;
				if (num > frameHeight * (nFrame - 1) || num < 0)
				{
					num = frameHeight * (nFrame - 1);
				}
				g.drawRegion(imgFrame, 0, num, frameWidth, frameHeight, trans, x, y, anchor);
			}
		}
		catch (Exception)
		{
		}
	}

	private bool RefreshLiveMetadata()
	{
		lock (ImgByName.SyncRoot)
		{
			Image image = liveMainImage?.img;
			if (image == null || !image.HasUsablePixels)
			{
				imgFrame = null;
				frameWidth = frameHeight = nFrame = 0;
				return false;
			}

			int frameCount = liveMainImage.nFrame;
			if (frameCount < 1) frameCount = 1;
			int width = image.getWidth();
			int height = image.getHeight() / frameCount;
			if (width < 1 || height < 1)
			{
				imgFrame = null;
				frameWidth = frameHeight = nFrame = 0;
				return false;
			}

			imgFrame = image;
			frameWidth = width;
			frameHeight = height;
			nFrame = frameCount;
			return true;
		}
	}
}
