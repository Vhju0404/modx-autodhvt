using System;

public struct TextStyle
{
	public TtfFont.Face face;
	public int color;
	public int align;
}

public class mGraphics
{
	public static int HCENTER = 1, VCENTER = 2, LEFT = 4, RIGHT = 8, TOP = 16, BOTTOM = 32;
	public const int BASELINE = 64, SOLID = 0, DOTTED = 1;
	public const int TRANS_MIRROR = 2, TRANS_MIRROR_ROT180 = 1, TRANS_MIRROR_ROT270 = 4, TRANS_MIRROR_ROT90 = 7;
	public const int TRANS_NONE = 0, TRANS_ROT180 = 3, TRANS_ROT270 = 6, TRANS_ROT90 = 5;
	public static int zoomLevel = 1;
	public static int addYWhenOpenKeyBoard;
	public int clipX, clipY, clipW, clipH;
	private int translateX, translateY;
	private int clipTranslateX, clipTranslateY;
	private int color;
	private int alpha = 255;
	private CpuFrame frame;

	public void SetTarget(CpuFrame target)
	{
		frame = target;
		reset();
	}
	public void translate(int tx, int ty) { translateX += tx; translateY += ty; }
	public void translate(float x, float y) { translate((int)x, (int)y); }
	public int getTranslateX() { return translateX; }
	public int getTranslateY() { return translateY; }
	public void setClip(int x, int y, int w, int h)
	{
		clipX = x; clipY = y; clipW = w < 0 ? 0 : w; clipH = h < 0 ? 0 : h;
		clipTranslateX = translateX; clipTranslateY = translateY; ApplyClip();
	}
	private void ApplyClip()
	{
		if (frame == null) return;
		int z = zoomLevel, x = (clipX + clipTranslateX) * z, y = (clipY + clipTranslateY) * z;
		int w = clipW * z, h = clipH * z;
		if (x < 0) { w += x; x = 0; } if (y < 0) { h += y; y = 0; }
		if (x + w > frame.W) w = frame.W - x; if (y + h > frame.H) h = frame.H - y;
		frame.ClipX = x; frame.ClipY = y; frame.ClipW = System.Math.Max(0, w); frame.ClipH = System.Math.Max(0, h);
	}
	public int getClipX() { return GameScr.cmx; }
	public int getClipY() { return GameScr.cmy; }
	public int getClipWidth() { return GameScr.gW; }
	public int getClipHeight() { return GameScr.gH; }
	public void setColor(int rgb) { color = rgb & 0xFFFFFF; alpha = 255; }
	public void setColor(int rgb, float a) { color = rgb & 0xFFFFFF; alpha = System.Math.Max(0, System.Math.Min(255, (int)(a * 255f))); }
	public void setBgColor(int rgb) { setColor(rgb); }
	public void fillRect(int x, int y, int w, int h) { Fill(x, y, w, h, color, alpha); }
	public void fillRect(int x, int y, int w, int h, int rgb, int a) { Fill(x, y, w, h, rgb, 127); }
	private void Fill(int x, int y, int w, int h, int rgb, int a)
	{
		if (!PresentationState.Active || frame == null) return; int z = zoomLevel;
		frame.FillRect((x + translateX) * z, (y + translateY) * z, w * z, h * z, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255, a);
	}
	public void drawRect(int x, int y, int w, int h)
	{
		fillRect(x, y, w, 1); fillRect(x, y, 1, h); fillRect(x + w, y, 1, h + 1); fillRect(x, y + h, w + 1, 1);
	}
	public void drawLine(int x1, int y1, int x2, int y2)
	{
		if (!PresentationState.Active || frame == null) return; int z = zoomLevel;
		frame.Line((x1 + translateX) * z, (y1 + translateY) * z, (x2 + translateX) * z, (y2 + translateY) * z, (color >> 16) & 255, (color >> 8) & 255, color & 255, alpha);
	}
	public void drawImage(Image image, int x, int y) { drawImage(image, x, y, TOP | LEFT); }
	public void drawImage(Image image, float x, float y, int anchor) { drawImage(image, (int)x, (int)y, anchor); }
	public void drawImageFog(Image image, int x, int y, int anchor) { drawImage(image, x, y, anchor); }
	public void drawImagaByDrawTexture(Image image, float x, float y) { drawImage(image, (int)x, (int)y, TOP | LEFT); }
	public void drawImage(Image image, int x, int y, int anchor)
	{
		if (image == null) return;
		int z = zoomLevel;
		Region(image, 0, 0, image.getRealImageWidth() / z, image.getRealImageHeight() / z, 0, x, y, anchor);
	}
	public void drawRegion(Image image, int sx, int sy, int w, int h, int transform, int x, int y, int anchor) { Region(image, sx, sy, w, h, transform, x, y, anchor); }
	public void drawRegion(Image image, CpuTexture texture, int sx, int sy, int w, int h, int transform, int x, int y, int anchor) { Region(image, texture, sx, sy, w, h, transform, x, y, anchor); }
	public void drawRegion(Image image, int sx, int sy, int w, int h, int transform, float x, float y, int anchor) { Region(image, sx, sy, w, h, transform, (int)x, (int)y, anchor); }
	public void drawRegion(Image image, int sx, int sy, int w, int h, int transform, int x, int y, int anchor, bool isClip) { Region(image, sx, sy, w, h, transform, x, y, anchor); }
	public void __drawRegion(Image image, int sx, int sy, int w, int h, int transform, float x, float y, int anchor) { Region(image, sx, sy, w, h, transform, (int)x, (int)y, anchor); }
	public void _drawRegion(Image image, float sx, float sy, int w, int h, int transform, int x, int y, int anchor) { Region(image, (int)sx, (int)sy, w, h, transform, x, y, anchor); }
	public void drawRegionGui(Image image, float sx, float sy, int w, int h, int transform, float x, float y, int anchor) { Region(image, (int)sx, (int)sy, w, h, transform, (int)x, (int)y, anchor); }
	public void drawRegion2(Image image, float sx, float sy, int w, int h, int transform, int x, int y, int anchor) { Region(image, (int)sx, (int)sy, w, h, transform, x, y, anchor); }
	private void Region(Image image, int sx, int sy, int w, int h, int transform, int x, int y, int anchor)
	{
		if (image == null || !IsRegionVisible(w, h, transform, x, y, anchor)) return;
		Region(image, null, sx, sy, w, h, transform, x, y, anchor);
	}
	internal bool IsRegionVisible(int w, int h, int transform, int x, int y, int anchor)
	{
		if (!PresentationState.Active || frame == null || frame.ClipW <= 0 || frame.ClipH <= 0 || w <= 0 || h <= 0) return false;
		int dw = transform >= 4 ? h : w, dh = transform >= 4 ? w : h;
		if ((anchor & RIGHT) != 0) x -= dw; else if ((anchor & HCENTER) != 0) x -= dw / 2;
		if ((anchor & BOTTOM) != 0) y -= dh; else if ((anchor & VCENTER) != 0) y -= dh / 2;
		long left = ((long)x + translateX) * zoomLevel, top = ((long)y + translateY) * zoomLevel;
		return left < frame.ClipX + frame.ClipW && top < frame.ClipY + frame.ClipH &&
			left + (long)dw * zoomLevel > frame.ClipX && top + (long)dh * zoomLevel > frame.ClipY;
	}
	private void Region(Image image, CpuTexture texture, int sx, int sy, int w, int h, int transform, int x, int y, int anchor)
	{
		if (frame == null || image == null || !IsRegionVisible(w, h, transform, x, y, anchor)) return;
		int z = zoomLevel;
		int dw = transform >= 4 ? h : w, dh = transform >= 4 ? w : h;
		if ((anchor & RIGHT) != 0) x -= dw; else if ((anchor & HCENTER) != 0) x -= dw / 2;
		if ((anchor & BOTTOM) != 0) y -= dh; else if ((anchor & VCENTER) != 0) y -= dh / 2;
		int destX = (x + translateX) * z, destY = (y + translateY) * z;
		int sourceX = sx * z, sourceY = sy * z, sourceW = w * z, sourceH = h * z;
		if (image.FileBacked)
		{
			int left = System.Math.Max(destX, frame.ClipX), top = System.Math.Max(destY, frame.ClipY);
			int visibleW = System.Math.Min(destX + dw * z, frame.ClipX + frame.ClipW) - left;
			int visibleH = System.Math.Min(destY + dh * z, frame.ClipY + frame.ClipH) - top;
			int rx = left - destX, ry = top - destY;
			(int ox, int oy) = transform switch
			{
				1 => (rx, sourceH - ry - visibleH), 2 => (sourceW - rx - visibleW, ry),
				3 => (sourceW - rx - visibleW, sourceH - ry - visibleH), 4 => (ry, rx),
				5 => (ry, sourceH - rx - visibleW), 6 => (sourceW - ry - visibleH, rx),
				7 => (sourceW - ry - visibleH, sourceH - rx - visibleW), _ => (rx, ry)
			};
			sourceX += ox; sourceY += oy;
			sourceW = transform >= 4 ? visibleH : visibleW;
			sourceH = transform >= 4 ? visibleW : visibleH;
			destX = left; destY = top;
		}
		using var pixels = image.AcquireRegionForDraw(sourceX, sourceY, sourceW, sourceH, out bool cropped, texture);
		texture = pixels.Texture;
		if (!Image.IsUsableTexture(texture, allowSinglePixel: cropped)) return;
		frame.Blit(pixels.Bytes, texture.width, texture.height, cropped ? 0 : sourceX, cropped ? 0 : sourceY,
			sourceW, sourceH, destX, destY, transform, -1, 255, image.TintAmount, image.TintColor, texture.BytesPerPixel, texture.Palette);
	}
	public void drawImageScale(Image image, int x, int y, int w, int h, int transform)
	{
		if (image == null || !IsRegionVisible(w, h, 0, x, y, TOP | LEFT)) return;
		int z = zoomLevel, dx = (x + translateX) * z, dy = (y + translateY) * z, dw = w * z, dh = h * z;
		int fullWidth = image.w, fullHeight = image.h;
		int left = System.Math.Max(dx, frame.ClipX) - dx, top = System.Math.Max(dy, frame.ClipY) - dy;
		int right = System.Math.Min(dx + dw, frame.ClipX + frame.ClipW) - dx;
		int bottom = System.Math.Min(dy + dh, frame.ClipY + frame.ClipH) - dy;
		if (image.FileBacked)
		{
			using var samples = image.AcquireScaledRegionForDraw(dw, dh, left, top, right - left, bottom - top, transform != 0);
			CpuTexture sampled = samples.Texture;
			if (!Image.IsUsableTexture(sampled, allowSinglePixel: true)) return;
			frame.Blit(samples.Bytes, sampled.width, sampled.height, 0, 0, sampled.width, sampled.height,
				dx + left, dy + top, 0, -1, 255, 0, 0, sampled.BytesPerPixel, sampled.Palette);
			return;
		}
		int firstX = (int)((long)left * fullWidth / dw), lastX = (int)((long)(right - 1) * fullWidth / dw);
		int sourceX = transform == 0 ? firstX : fullWidth - 1 - lastX;
		int sourceY = (int)((long)top * fullHeight / dh);
		int sourceW = lastX - firstX + 1;
		int sourceH = (int)((long)(bottom - 1) * fullHeight / dh) - sourceY + 1;
		using var pixels = image.AcquireRegionForDraw(sourceX, sourceY, sourceW, sourceH, out bool cropped);
		CpuTexture texture = pixels.Texture;
		if (!Image.IsUsableTexture(texture, allowSinglePixel: cropped)) return;
		frame.StretchBlit(pixels.Bytes, fullWidth, fullHeight, transform == 0 ? 0 : fullWidth - 1, 0,
			transform == 0 ? fullWidth : -fullWidth, fullHeight, dx, dy, dw, dh,
			cropped ? sourceX : 0, cropped ? sourceY : 0, texture.width, texture.height, texture.BytesPerPixel, texture.Palette);
	}
	public void drawImageSimple(Image image, int x, int y) { drawImage(image, x, y); }
	public void drawRoundRect(int x, int y, int w, int h, int aw, int ah) { drawRect(x, y, w, h); }
	public void fillRoundRect(int x, int y, int w, int h, int aw, int ah) { fillRect(x, y, w, h); }
	public void fillTrans(Image img, int x, int y, int w, int h)
	{
		if (!PresentationState.Active || img == null || w <= 0 || h <= 0 || !img.HasUsablePixels) return;
		int tileWidth = img.getWidth(), tileHeight = img.getHeight();
		if (tileWidth <= 0 || tileHeight <= 0) return;
		int right = x + w, bottom = y + h;
		for (int yy = y; yy < bottom; yy += tileHeight)
			for (int xx = x; xx < right; xx += tileWidth)
				drawImage(img, xx, yy);
	}
	public void fillArg(int i, int j, int k, int l, int m, int n) { fillRect(i, j, k, l); }
	public void reset()
	{
		translateX = translateY = clipTranslateX = clipTranslateY = 0; color = 0; alpha = 255;
		if (frame != null) { clipX = clipY = 0; clipW = frame.W / zoomLevel; clipH = frame.H / zoomLevel; frame.ResetClip(); }
	}
	public void DrawTtf(string text, int x, int y, TextStyle style)
	{
		if (!PresentationState.Active || frame == null || style.face == null || text == null || frame.ClipW <= 0 || frame.ClipH <= 0) return;
		if (style.align == mFont.CENTER || style.align == mFont.RIGHT)
		{
			float width = TtfFont.AdvanceOf(style.face, text) / zoomLevel;
			if (style.align == mFont.CENTER) x -= (int)(width / 2); else x -= (int)width;
		}
		float pen = (x + translateX) * zoomLevel, baseline = (y + translateY) * zoomLevel + style.face.ascent;
		int rgb = style.color;
		for (int i = 0; i < text.Length; i++)
		{
			TtfFont.G glyph = TtfFont.GetGlyphForClip(style.face, text[i], frame, (int)pen, (int)baseline);
            using var mask = glyph.AcquireMask();
            if (!mask.Bytes.IsEmpty) frame.BlitMask(mask.Bytes, glyph.w, glyph.h, 0, 0, glyph.w, glyph.h, (int)pen + glyph.ox, (int)baseline + glyph.oy, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255, 255);
			pen += glyph.adv;
		}
	}
	public static int getImageWidth(Image image) { return Image.getImageWidth(image); }
	public static int getImageHeight(Image image) { return Image.getImageHeight(image); }
	public static int getRealImageWidth(Image image) { return image == null ? 0 : image.getRealImageWidth(); }
	public static int getRealImageHeight(Image image) { return image == null ? 0 : image.getRealImageHeight(); }
	public static int blendColor(float level, int c, int blend) { int r=(int)(((c>>16)&255)*(1-level)+((blend>>16)&255)*level), g=(int)(((c>>8)&255)*(1-level)+((blend>>8)&255)*level), b=(int)((c&255)*(1-level)+(blend&255)*level); return (r<<16)|(g<<8)|b; }
	public static Image blend(Image image, float level, int rgb) { return image; }
	public void CreateLineMaterial() { }
	public void drawlineGL(MyVector lines)
	{
		if (lines == null) return; for (int i = 0; i < lines.size(); i++) { mLine line = lines.elementAt(i) as mLine; if (line != null) { setColor(((int)(line.r*255)<<16)|((int)(line.g*255)<<8)|(int)(line.b*255)); drawLine(line.x1,line.y1,line.x2,line.y2); } }
	}
	public void drawLine(mGraphics g, int x, int y, int xTo, int yTo, int nLine, int rgb) { setColor(rgb); drawLine(x, y, xTo, yTo); }
}
