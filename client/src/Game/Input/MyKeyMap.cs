public class MyKeyMap
{
	public const int KeyF1 = 1073741882;
	public const int KeyF2 = 1073741883;
	public const int KeyF3 = 1073741884;
	public const int KeyEquals = 61;

	public static int map(int key)
	{
		if (key == KeyF1) return -21;
		if (key == KeyF2) return -22;
		if (key == KeyF3) return -23;
		if (key == KeyEquals) return -25;
		if (key >= 'A' && key <= 'Z') return key + 32;
		if ((key >= 'a' && key <= 'z') || (key >= '0' && key <= '9')) return key;
		switch (key)
		{
			case 32: return 32;
			case 8: return -8;
			case 13: return -5;
			case 9: return -26;
			case 45: return 45;
			case 95: return 95;
			case 46: return 46;
			case 64: return 64;
			case 1073741906: return -1;
			case 1073741905: return -2;
			case 1073741904: return -3;
			case 1073741903: return -4;
			default: return 0;
		}
	}
}
