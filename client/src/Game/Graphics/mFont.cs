using System;
using System.Collections;
using System.Collections.Generic;

public class mFont
{
	private const string BitmapChars = " 0123456789+-*='_?.,<>/[]{}!@#$%^&*():aáàảãạâấầẩẫậăắằẳẵặbcdđeéèẻẽẹêếềểễệfghiíìỉĩịjklmnoóòỏõọôốồổỗộơớờởỡợpqrstuúùủũụưứừửữựvxyýỳỷỹỵzwAÁÀẢÃẠĂẰẮẲẴẶÂẤẦẨẪẬBCDĐEÉÈẺẼẸÊẾỀỂỄỆFGHIÍÌỈĨỊJKLMNOÓÒỎÕỌÔỐỒỔỖỘƠỚỜỞỠỢPQRSTUÚÙỦŨỤƯỨỪỬỮỰVXYÝỲỶỸỴZW";
	private const string NumberChars = " 0123456789+-";
	private static readonly int[] OutlineColors = { 6029312, 7169025, 7680, 0, 9264, 6029312, 0 };
	private static readonly int[] BigColors = { 0xFF0000, 0xFFFF00, 0x00CC00, 0xFFFFFF, 40404, 0xFF0000, 0 };
	private static readonly Lazy<Dictionary<char, int>> BitmapCharIndices =
		new Lazy<Dictionary<char, int>>(() => BuildCharIndices(BitmapChars));
	private static readonly Lazy<Dictionary<char, int>> NumberCharIndices =
		new Lazy<Dictionary<char, int>>(() => BuildCharIndices(NumberChars));
	public static int LEFT=0, RIGHT=1, CENTER=2;
	public static int RED=0, YELLOW=1, GREEN=2, FATAL=3, MISS=4, ORANGE=5, ADDMONEY=6, MISS_ME=7, FATAL_ME=8, HP=9, MP=10;
	public static int yAddFont;
	public static int[] colorJava = {0,16711680,6520319,16777215,16755200,5449989,21285,52224,7386228,16771788,0,65535,21285,16776960,5592405,16742263,33023,8701737,15723503,7999781,16768815,14961237,4124899,4671303,16096312,16711680,16755200,52224,16777215,6520319,16096312};
	public static mFont gI,tahoma_7b_red,tahoma_7b_blue,tahoma_7b_white,tahoma_7b_yellow,tahoma_7b_yellowSmall,tahoma_7b_dark,tahoma_7b_green2,tahoma_7b_green,tahoma_7b_focus,tahoma_7b_unfocus;
	public static mFont tahoma_7,tahoma_7_blue1,tahoma_7_blue1Small,tahoma_7_green2,tahoma_7_yellow,tahoma_7_grey,tahoma_7_red,tahoma_7_blue,tahoma_7_green,tahoma_7_white,tahoma_8b;
	public static mFont number_yellow,number_red,number_green,number_gray,number_orange,bigNumber_red,bigNumber_While,bigNumber_yellow,bigNumber_green,bigNumber_orange,bigNumber_blue,bigNumber_black;
	public static mFont nameFontRed,nameFontYellow,nameFontGreen,tahoma_7_greySmall,tahoma_7b_yellowSmall2,tahoma_7b_green2Small,tahoma_7_whiteSmall,tahoma_7b_greenSmall;
	public static sbyte cl__white,cl__yellow,cl__yellowSmall,cl_dark=0,cl_green=1,cl__blue=2,cl_red=3;
	public sbyte id;
	public int fstyle;
	public int color1=0xFFFFFF,color2=0x808080;
	private int space,height,yAdd;
	private Image imgFont;
	private string strFont,pathImage;
	private BitmapFontMetrics.Glyph[] fImages;
	private string family="chelthm";
	private TtfFont.Face face;
	private readonly Dictionary<char, int> charIndices;
	private bool bitmapImageLoadAttempted;

	public mFont(string chars,string imagePath,string dataPath,int spacing)
	{
		strFont=chars; pathImage=imagePath; space=spacing;
		charIndices = chars == null ? null :
			string.Equals(chars, BitmapChars, StringComparison.Ordinal) ? BitmapCharIndices.Value :
			string.Equals(chars, NumberChars, StringComparison.Ordinal) ? NumberCharIndices.Value : BuildCharIndices(chars);
		BitmapFontMetrics metrics=BitmapFontMetrics.Get(dataPath);
		fImages=metrics.Glyphs; height=metrics.Height;
	}
	public mFont(sbyte fontId)
	{
		id=fontId;
		if((id>0&&id<10)||id==19){family="barmeneb";yAdd=1;} else if(id>=10&&id<=24){family="chelthm";yAdd=2;} else if(id>24) family="staccato";
		color1=color2=id<colorJava.Length?colorJava[id]:0xFFFFFF;
	}
	public static void init()
	{
		TtfFont.Get("chelthm", mGraphics.zoomLevel);
		TtfFont.Get("barmeneb", mGraphics.zoomLevel);
		TtfFont.Get("staccato", mGraphics.zoomLevel);
		if (mGraphics.zoomLevel == 1)
		{
			tahoma_7b_red = Bitmap("tahoma_7b_red", "tahoma_7b");
			tahoma_7b_blue = Bitmap("tahoma_7b_blue", "tahoma_7b");
			tahoma_7b_white = Bitmap("tahoma_7b_white", "tahoma_7b");
			tahoma_7b_yellow = Bitmap("tahoma_7b_yellow", "tahoma_7b");
			tahoma_7b_yellowSmall = Bitmap("tahoma_7b_yellow", "tahoma_7b");
			tahoma_7b_dark = Bitmap("tahoma_7b_brown", "tahoma_7b");
			tahoma_7b_green2 = Bitmap("tahoma_7b_green2", "tahoma_7b");
			tahoma_7b_green = Bitmap("tahoma_7b_green", "tahoma_7b");
			tahoma_7b_focus = Bitmap("tahoma_7b_focus", "tahoma_7b");
			tahoma_7b_unfocus = Bitmap("tahoma_7b_unfocus", "tahoma_7b");
			tahoma_7 = Bitmap("tahoma_7", "tahoma_7");
			tahoma_7_blue1 = Bitmap("tahoma_7_blue1", "tahoma_7");
			tahoma_7_blue1Small = tahoma_7_blue1;
			tahoma_7_green2 = Bitmap("tahoma_7_green2", "tahoma_7");
			tahoma_7_yellow = Bitmap("tahoma_7_yellow", "tahoma_7");
			tahoma_7_grey = Bitmap("tahoma_7_grey", "tahoma_7");
			tahoma_7_red = Bitmap("tahoma_7_red", "tahoma_7");
			tahoma_7_blue = Bitmap("tahoma_7_blue", "tahoma_7");
			tahoma_7_green = Bitmap("tahoma_7_green", "tahoma_7");
			tahoma_7_white = Bitmap("tahoma_7_white", "tahoma_7");
			tahoma_8b = Bitmap("tahoma_8b", "tahoma_8b", -1);
			number_yellow = BitmapNumber("number_yellow");
			number_red = BitmapNumber("number_red");
			number_green = BitmapNumber("number_green");
			number_gray = BitmapNumber("number_gray");
			number_orange = BitmapNumber("number_orange");
			bigNumber_red = number_red;
			bigNumber_While = tahoma_7b_white;
			bigNumber_yellow = number_yellow;
			bigNumber_green = number_green;
			bigNumber_orange = number_orange;
			bigNumber_blue = tahoma_7_blue1;
			nameFontRed = tahoma_7_red;
			nameFontYellow = tahoma_7_yellow;
			nameFontGreen = tahoma_7_green;
			tahoma_7_greySmall = tahoma_7_grey;
			tahoma_7b_yellowSmall2 = tahoma_7_yellow;
			tahoma_7b_green2Small = tahoma_7b_green2;
			tahoma_7_whiteSmall = tahoma_7_white;
			tahoma_7b_greenSmall = tahoma_7b_green;
			return;
		}
		gI=new mFont(0); tahoma_7b_red=new mFont(1); tahoma_7b_blue=new mFont(2); tahoma_7b_white=new mFont(3); tahoma_7b_yellow=new mFont(4); tahoma_7b_yellowSmall=tahoma_7b_yellow;
		tahoma_7b_dark=new mFont(5); tahoma_7b_green2=new mFont(6); tahoma_7b_green=new mFont(7); tahoma_7b_focus=new mFont(8); tahoma_7b_unfocus=new mFont(9);
		tahoma_7=new mFont(10); tahoma_7_blue1=new mFont(11); tahoma_7_blue1Small=tahoma_7_blue1; tahoma_7_green2=new mFont(12); tahoma_7_yellow=new mFont(13); tahoma_7_grey=new mFont(14); tahoma_7_red=new mFont(15); tahoma_7_blue=new mFont(16); tahoma_7_green=new mFont(17); tahoma_7_white=new mFont(18); tahoma_8b=new mFont(19);
		number_yellow=new mFont(20); number_red=new mFont(21); number_green=new mFont(22); number_gray=new mFont(23); number_orange=new mFont(24);
		bigNumber_red=new mFont(25); bigNumber_yellow=new mFont(26); bigNumber_green=new mFont(27); bigNumber_While=new mFont(28); bigNumber_blue=new mFont(29); bigNumber_orange=new mFont(30); bigNumber_black=new mFont(31);
		nameFontRed=tahoma_7b_red; nameFontYellow=tahoma_7_yellow; nameFontGreen=tahoma_7_green; tahoma_7_greySmall=tahoma_7_grey; tahoma_7b_yellowSmall2=tahoma_7_yellow; tahoma_7b_green2Small=tahoma_7b_green2; tahoma_7_whiteSmall=tahoma_7_white; tahoma_7b_greenSmall=tahoma_7b_green;
		yAddFont=mGraphics.zoomLevel==1?-3:1;
	}
	private static mFont Bitmap(string imageName, string dataName, int spacing = 0)
	{
		return new mFont(BitmapChars, "/myfont/" + imageName + ".png", "/myfont/" + dataName, spacing);
	}
	private static mFont BitmapNumber(string imageName)
	{
		return new mFont(NumberChars, "/myfont/" + imageName + ".png", "/myfont/number", 0);
	}
	public void setHeight(int value){height=value;}
	public int setColor(int rgb){return rgb&0xFFFFFF;}
	public int bigColor(int value){return BigColors[System.Math.Max(0,System.Math.Min(BigColors.Length-1,value-25))];}
	public int setColorFont(sbyte value){return colorJava[value];}
	public void setColorByID(int value){color1=color2=colorJava[value];}
	public void setTypePaint(mGraphics g,string text,int x,int y,int align,sbyte idFont)
	{
		int use=idFont>0?idFont:id;
		x--;
		if(id>24)
		{
			color1=color2=OutlineColors[id-25];
			_drawString(g,text,x+1,y,align); _drawString(g,text,x-1,y,align);
			_drawString(g,text,x,y-1,align); _drawString(g,text,x,y+1,align);
			_drawString(g,text,x+1,y+1,align); _drawString(g,text,x+1,y-1,align);
			_drawString(g,text,x-1,y-1,align); _drawString(g,text,x-1,y+1,align);
			color1=color2=bigColor(id);
		}
		else setColorByID(use);
		_drawString(g,text,x,y-yAdd,align);
	}
	private void DrawTtf(mGraphics g,string text,int x,int y,int align,int rgb){if(face==null)face=TtfFont.Get(family,mGraphics.zoomLevel);g.DrawTtf(text,x,y+yAddFont+2,new TextStyle{face=face,color=rgb,align=align});}
	public void drawString(mGraphics g,string text,int x,int y,int align)
	{
		if (mGraphics.zoomLevel == 1 && fImages != null && strFont != null)
		{
			ensureBitmapImage();
			if (imgFont != null) { DrawBitmap(g, text, x, y, align, null); return; }
		}
		setTypePaint(g,text,x,y,align,0);
	}
	private void DrawBitmap(mGraphics g,string text,int x,int y,int align,mFont border)
	{
		if(text==null || imgFont==null || fImages==null || strFont==null)return;
		int px=align==RIGHT?x-getWidth(text):align==CENTER?x-(getWidth(text)>>1):x;
		for(int i=0;i<text.Length;i++)
		{
			int n=FindGlyphIndex(text[i]);
			if(n<0)n=0;
			if(n>=fImages.Length)continue;
			BitmapFontMetrics.Glyph q=fImages[n];
			int sx=q.X, sy=q.Y, width=q.Width, glyphHeight=q.Height;
			if(sy+glyphHeight>imgFont.getRealImageHeight())
			{
				sy-=imgFont.getRealImageHeight();
				sx=imgFont.getRealImageWidth()/2;
			}
			if(border!=null && !GameCanvas.lowGraphic && border.imgFont!=null)
			{
				g.drawRegion(border.imgFont,sx,sy,width,glyphHeight,0,px+1,y,mGraphics.TOP|mGraphics.LEFT);
				g.drawRegion(border.imgFont,sx,sy,width,glyphHeight,0,px,y+1,mGraphics.TOP|mGraphics.LEFT);
			}
			g.drawRegion(imgFont,sx,sy,width,glyphHeight,0,px,y,mGraphics.TOP|mGraphics.LEFT);
			px+=width+space;
		}
	}
	public void drawStringBorder(mGraphics g,string text,int x,int y,int align){drawString(g,text,x,y,align);}
	public void drawStringBorder(mGraphics g,string text,int x,int y,int align,mFont border){drawStringBd(g,text,x,y,align,border);}
	public void drawStringBd(mGraphics g,string text,int x,int y,int align,mFont border){setTypePaint(g,text,x-1,y-1,align,0);setTypePaint(g,text,x-1,y+1,align,0);setTypePaint(g,text,x+1,y-1,align,0);setTypePaint(g,text,x+1,y+1,align,0);setTypePaint(g,text,x,y-1,align,0);setTypePaint(g,text,x,y+1,align,0);setTypePaint(g,text,x+1,y,align,0);setTypePaint(g,text,x-1,y,align,0);setTypePaint(g,text,x,y,align,0);}
	public void drawString(mGraphics g,string text,int x,int y,int align,mFont border)
	{
		if (mGraphics.zoomLevel == 1 && fImages != null && strFont != null)
		{
			ensureBitmapImage();
			if (imgFont != null)
			{
				if (border != null) border.ensureBitmapImage();
				DrawBitmap(g, text, x, y, align, border);
				return;
			}
		}
		if(border!=null)setTypePaint(g,text,x,y+1,align,border.id);
		setTypePaint(g,text,x,y,align,0);
	}
	public MyVector splitFontVector(string src,int lineWidth){MyVector v=new MyVector();foreach(string s in Wrap(src,lineWidth))v.addElement(s);return v;}
	public string splitFirst(string text){string[] p=text.Split(' ',2);return p[0];}
	public string[] splitStrInLine(string src,int lineWidth){return Wrap(src,lineWidth);}
	public ArrayList splitStrInLineA(string src,int lineWidth){ArrayList a=new ArrayList();a.AddRange(Wrap(src,lineWidth));return a;}
	public string[] splitFontArray(string src,int lineWidth){return Wrap(src,lineWidth);}
	private string[] Wrap(string src,int width)
	{
		if(src==null)return new string[]{string.Empty}; ArrayList lines=new ArrayList();
		foreach(string paragraph in src.Replace("\b","\n").Split('\n')){string line="";foreach(string word in paragraph.Split(' ')){string next=line.Length==0?word:line+" "+word;if(line.Length>0&&getWidth(next)>width){lines.Add(line);line=word;}else line=next;}lines.Add(line);}string[] result=new string[lines.Count];lines.CopyTo(result);return result;
	}
	public bool compare(string source,string value){return source!=null&&value!=null&&source.IndexOf(value,StringComparison.OrdinalIgnoreCase)>=0;}
	public int getWidth(string text){if(text==null)return 0;if(mGraphics.zoomLevel==1&&fImages!=null&&strFont!=null){int n=0;foreach(char c in text){int i=FindGlyphIndex(c);if(i<0)i=0;if(i<fImages.Length)n+=fImages[i].Width+space;}return n;}return getWidthExactOf(text);}
	private int FindGlyphIndex(char c)
	{
		if (charIndices != null) return charIndices.TryGetValue(c, out int index) ? index : -1;
		return strFont.IndexOf(c);
	}
	private static Dictionary<char, int> BuildCharIndices(string chars)
	{
		var indices = new Dictionary<char, int>(chars.Length);
		for (int i = 0; i < chars.Length; i++)
			if (!indices.ContainsKey(chars[i])) indices.Add(chars[i], i);
		return indices;
	}
	public int getWidthExactOf(string text){if(text==null)return 0;if(face==null)face=TtfFont.Get(family,mGraphics.zoomLevel);return (int)(TtfFont.AdvanceOf(face,text)/mGraphics.zoomLevel);}
	public int getWidthNotExactOf(string text){return getWidthExactOf(text);}
	public int getHeight(){if(mGraphics.zoomLevel==1&&height>0)return height;if(face==null)face=TtfFont.Get(family,mGraphics.zoomLevel);return face==null?10:(int)((face.lineSpacing+2)/mGraphics.zoomLevel);}
	public void _drawString(mGraphics g,string text,int x,int y,int align){DrawTtf(g,text,x,y,align,color1);}
	public static string[] splitStringSv(string text,string separator){return text.Split(new[]{separator},StringSplitOptions.None);}
	private void ensureBitmapImage()
	{
		if (!bitmapImageLoadAttempted) reloadImage();
	}
	public void reloadImage()
	{
		if (!PresentationState.Active) return;
		if (pathImage == null) return;
		bitmapImageLoadAttempted = true;
		imgFont = GameCanvas.loadImage(pathImage);
	}
	public void freeImage(){imgFont=null;bitmapImageLoadAttempted=false;}
	public static mFont GetFont(sbyte colorCode)
	{
		return colorCode switch
		{
			0 => tahoma_7b_dark,
			1 => tahoma_7b_green,
			2 => tahoma_7b_blue,
			3 => tahoma_7_red,
			4 => tahoma_7_green,
			5 => tahoma_7_blue,
			7 => tahoma_7b_red,
			_ => tahoma_7
		};
	}
}
